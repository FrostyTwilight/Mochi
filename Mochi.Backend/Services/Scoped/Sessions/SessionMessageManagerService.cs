using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Mochi.Backend.Models.Databases;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Text;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class SessionMessageManagerService : IAsyncDisposable
    {
        private readonly IOptions<MochiConfig> _options;
        private readonly SessionFileService _file;
        private readonly GlobalEventService _events;
        private readonly AsyncMessageContext<MessageContext> _database;

        private readonly Stopwatch _autoRefresh = new();
        public SessionMessageManagerService(SessionFileService file,
            IOptions<MochiConfig> _options,
            GlobalEventService events)
        {
            _file = file;
            this._options = _options;
            _events = events;

            var dbPath = file.GetFullPath("messages.db");
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                // The context lives for the whole session, so pooling would only
                // keep the database file open after the session has been closed.
                Pooling = false
            }.ToString();
            var options = new DbContextOptionsBuilder<MessageContext>()
                .UseSqlite(connectionString)
                .Options;

            _database = new AsyncMessageContext<MessageContext>(
                () => new MessageContext(options), EnsureMessageSchema);

            _autoRefresh.Start();

            FlushMessageChunksAsync().GetAwaiter().GetResult();
        }

        private static void EnsureMessageSchema(MessageContext database)
        {
            database.Database.EnsureCreated();
            // EnsureCreated does not update existing session databases.
            database.Database.ExecuteSqlRaw(
                "CREATE INDEX IF NOT EXISTS IX_Messages_ToolCallId_Kind " +
                "ON Messages (ToolCallId, Kind)");
            database.Database.ExecuteSqlRaw(
                "CREATE INDEX IF NOT EXISTS IX_Messages_Kind_Id " +
                "ON Messages (Kind, Id)");

            var connection = (SqliteConnection)database.Database.GetDbConnection();
            var closeConnection = connection.State != ConnectionState.Open;
            if (closeConnection)
            {
                connection.Open();
            }
            try
            {
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT 1 FROM pragma_table_info('Messages') WHERE name = 'FinishReason'";
                if (command.ExecuteScalar() is null)
                {
                    database.Database.ExecuteSqlRaw(
                        "ALTER TABLE Messages ADD COLUMN FinishReason TEXT NULL");
                }
            }
            finally
            {
                if (closeConnection)
                {
                    connection.Close();
                }
            }
        }

        public string SessionId => _file.SessionId;

        public Task AppendMessageAsync(Message msg)
        {
            return _database.InvokeAsync(database =>
            {
                FlushMessageChunks(database);

                database.Messages.Add(msg);
                if (msg.Kind == Message.MessageKind.Toolcall)
                {
                    var rawToolCallId = msg.ToolCallId;
                    if (string.IsNullOrEmpty(rawToolCallId))
                    {
                        throw new InvalidOperationException(
                            "A Toolcall message requires a non-empty ToolCallId.");
                    }
                    // The stored message ID is only available after the first save.
                    using var transaction = database.Database.BeginTransaction();
                    database.SaveChanges();
                    msg.ToolCallId = ToolcallIds.Create(
                        _file.SessionId, msg.Id, rawToolCallId);
                    database.SaveChanges();
                    transaction.Commit();
                }
                else
                {
                    database.SaveChanges();
                }

                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.MessageAppended,
                    SessionId = _file.SessionId,
                    Message = msg
                });
            });
        }

        public Task AppendMessageChunkAsync(MessageContentChunk chunk)
        {
            return _database.InvokeAsync(database =>
            {
                database.Chunks.Add(chunk);
                database.SaveChanges();

                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.MessageChunkAppended,
                    SessionId = _file.SessionId,
                    Chunk = chunk
                });

                if(_autoRefresh.Elapsed.TotalSeconds > _options.Value.AutoFlushChunkTime)
                {
                    _autoRefresh.Restart();
                    FlushMessageChunks(database);
                }
            });
        }

        public Task<List<Message>> GetLastMessagesAsync(int skip, int take)
        {
            return _database.InvokeAsync(database => database.Messages
                .AsNoTracking()
                .Where(x => !x.IsDeleted)
                .OrderByDescending(x => x.Id)
                .Skip(skip)
                .Take(take)
                .OrderBy(x => x.Id)
                .ToList());
        }

        public Task<Message?> GetToolcallAsync(string toolCallId)
        {
            return _database.InvokeAsync(database => database.Messages
                .AsNoTracking()
                .Where(x =>
                    !x.IsDeleted &&
                    x.Kind == Message.MessageKind.Toolcall &&
                    x.ToolCallId == toolCallId)
                .OrderByDescending(x => x.Id)
                .FirstOrDefault());
        }

        public Task<bool> HasToolcallResultAsync(string toolCallId, long afterId)
        {
            return _database.InvokeAsync(database => database.Messages.Any(x =>
                !x.IsDeleted &&
                x.Kind == Message.MessageKind.ToolcallResult &&
                x.ToolCallId == toolCallId &&
                x.Id > afterId));
        }

        public Task<int> GetMessagesCountAsync()
        {
            return _database.InvokeAsync(database =>
                database.Messages.Where(x => !x.IsDeleted).Count());
        }

        public Task<Message> GetMessageByIdAsync(long id)
        {
            return _database.InvokeAsync(database =>
                database.Messages.AsNoTracking().First(x => x.Id == id));
        }

        public Task<List<Message>> GetMessagesAfterAsync(long id)
        {
            return _database.InvokeAsync(database =>
                database.Messages.AsNoTracking()
                    .Where(x => x.Id > id && !x.IsDeleted)
                    .ToList());
        }

        public Task<long?> GetLastCompactMessageIdAsync()
        {
            return _database.InvokeAsync(database => database.Messages
                .AsNoTracking()
                .Where(x => x.Kind == Message.MessageKind.Compact && !x.IsDeleted)
                .OrderByDescending(x => x.Id)
                .Select(x => (long?)x.Id)
                .FirstOrDefault());
        }

        public Task SetMessageFinishReasonAsync(long id, string finishReason)
        {
            return _database.InvokeAsync(database =>
            {
                var message = database.Messages.First(x => x.Id == id);
                message.FinishReason = finishReason;
                database.SaveChanges();
            });
        }

        public Task FlushMessageChunksAsync()
        {
            return _database.InvokeAsync(FlushMessageChunks);
        }

        private void FlushMessageChunks(MessageContext database)
        {
            var chunks = database.Chunks.OrderBy(x => x.Id).ToList();
            Dictionary<long, (Message parent, 
                StringBuilder content, 
                StringBuilder reasoning,
                StringBuilder tcfArgs)> contents = [];
            foreach(var v in chunks)
            {
                if(!contents.TryGetValue(v.Parent, out var ct))
                {
                    ct.parent = database.Messages.First(x => x.Id == v.Parent);
                    ct.content = new();
                    ct.content.Append(ct.parent.Content);

                    ct.reasoning = new();
                    ct.reasoning.Append(ct.parent.ReasoningContent);

                    ct.tcfArgs = new();
                    ct.tcfArgs.Append(ct.parent.ToolCallFuncArgs);

                    contents.Add(v.Parent, ct);
                }

                ct.content.Append(v.ChunkContent);
                ct.reasoning.Append(v.ChunkReasoningContent);
                ct.tcfArgs.Append(v.ToolCallFunctionArgs);

                database.Chunks.Remove(v);
            }

            foreach((var p, (var parent, var c, var r, var tcfArgs)) in contents)
            {
                parent.LastUpdatedAt = DateTime.UtcNow.ToBinary();
                parent.Content = c.ToString();
                parent.ReasoningContent = r.ToString();
                parent.ToolCallFuncArgs = tcfArgs.ToString();
            }
            database.SaveChanges();
            foreach((_, (var parent, _, _, _)) in contents)
            {
                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.MessageChunkFlushed,
                    SessionId = _file.SessionId,
                    Message = parent
                });
            }
        }

        async ValueTask IAsyncDisposable.DisposeAsync()
        {
            await _database.DisposeAsync();
        }
    }
}
