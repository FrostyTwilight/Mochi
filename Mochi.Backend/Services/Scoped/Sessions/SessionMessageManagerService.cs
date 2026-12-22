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
        private readonly IOptions<BackendConfig> _options;
        private readonly SessionFileService _file;
        private readonly GlobalEventService _events;
        private readonly SessionMetadataService _metadata;
        private readonly AsyncMessageContext<MessageContext> _database;
        private readonly Stopwatch _autoRefresh = new();
        private readonly List<MessageContentChunk> _pendingChunks = [];
        private long _nextChunkId;

        public SessionMessageManagerService(SessionFileService file,
            IOptions<BackendConfig> options,
            GlobalEventService events,
            SessionMetadataService metadata)
        {
            _file = file;
            _options = options;
            _events = events;
            _metadata = metadata;

            var dbPath = file.GetFullPath("messages.db");
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                Pooling = true
            }.ToString();
            var contextOptions = new DbContextOptionsBuilder<MessageContext>()
                .UseSqlite(connectionString)
                .Options;

            _database = new AsyncMessageContext<MessageContext>(
                () => new MessageContext(contextOptions), EnsureMessageSchema);

            _autoRefresh.Start();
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
                command.CommandText =
                    "SELECT 1 FROM pragma_table_info('Messages') WHERE name = 'IsDeleted'";
                if (command.ExecuteScalar() is not null)
                {
                    database.Database.ExecuteSqlRaw(
                        "ALTER TABLE Messages DROP COLUMN IsDeleted");
                }
                command.CommandText =
                    "SELECT 1 FROM pragma_table_info('Messages') WHERE name = 'Usage'";
                if (command.ExecuteScalar() is null)
                {
                    database.Database.ExecuteSqlRaw(
                        "ALTER TABLE Messages ADD COLUMN Usage TEXT NULL");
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

        public async Task AppendMessageAsync(Message msg, string? requestId = null)
        {
            await _database.InvokeAsync(database =>
            {
                FlushMessageChunks(database);

                if (msg.Kind == Message.MessageKind.Toolcall)
                {
                    if (string.IsNullOrEmpty(msg.ToolCallId))
                    {
                        throw new InvalidOperationException(
                            "A Toolcall message requires a non-empty ToolCallId.");
                    }
                    msg.ToolCallId = ToolcallIds.Create(msg.ToolCallId);
                }
                database.Messages.Add(msg);
                database.SaveChanges();

                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.MessageAppended,
                    SessionId = _file.SessionId,
                    Message = msg,
                    RequestId = requestId
                });
            });
            if (msg.Kind == Message.MessageKind.Compact)
            {
                await _metadata.SetInvalidAsync(false);
            }
        }

        public Task AppendMessageChunkAsync(MessageContentChunk chunk)
        {
            return _database.InvokeAsync(database =>
            {
                chunk.Id = ++_nextChunkId;
                _pendingChunks.Add(chunk);

                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.MessageChunkAppended,
                    SessionId = _file.SessionId,
                    Chunk = chunk
                });

                if (_autoRefresh.Elapsed.TotalSeconds > _options.Value.AutoFlushChunkTime)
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
                .OrderByDescending(x => x.Id)
                .Skip(skip)
                .Take(take)
                .OrderBy(x => x.Id)
                .ToList());
        }

        public Task<int> DeleteMessagesFromAsync(long messageId)
        {
            return _database.InvokeAsync(database =>
            {
                if (!database.Messages.Any(x => x.Id == messageId))
                {
                    throw new InvalidOperationException(
                        $"The message '{messageId}' does not exist.");
                }
                FlushMessageChunks(database);
                var deleted = database.Messages
                    .Where(x => x.Id >= messageId)
                    .ExecuteDelete();
                database.ChangeTracker.Clear();
                return deleted;
            });
        }

        public Task<Message?> GetToolcallAsync(string toolCallId)
        {
            return _database.InvokeAsync(database => database.Messages
                .AsNoTracking()
                .Where(x =>
                    x.Kind == Message.MessageKind.Toolcall &&
                    x.ToolCallId == toolCallId)
                .OrderByDescending(x => x.Id)
                .FirstOrDefault());
        }

        public Task<bool> HasToolcallResultAsync(string toolCallId, long afterId)
        {
            return _database.InvokeAsync(database => database.Messages.Any(x =>
                x.Kind == Message.MessageKind.ToolcallResult &&
                x.ToolCallId == toolCallId &&
                x.Id > afterId));
        }

        public Task<List<Message>> GetPendingToolcallsAsync(
            string[]? toolCallIds = null)
        {
            return _database.InvokeAsync(database =>
            {
                var lastCompactId = database.Messages
                    .AsNoTracking()
                    .Where(x =>
                        x.Kind == Message.MessageKind.Compact && !x.IsBroken)
                    .OrderByDescending(x => x.Id)
                    .Select(x => (long?)x.Id)
                    .FirstOrDefault() ?? 0;
                var query = database.Messages
                    .AsNoTracking()
                    .Where(x =>
                        x.Kind == Message.MessageKind.Toolcall &&
                        !x.IsBroken &&
                        x.Id > lastCompactId &&
                        !database.Messages.Any(result =>
                            result.Kind == Message.MessageKind.ToolcallResult &&
                            !result.IsBroken &&
                            result.ToolCallId == x.ToolCallId &&
                            result.Id > x.Id));
                if (toolCallIds is not null)
                {
                    query = query.Where(x => toolCallIds.Contains(x.ToolCallId!));
                }
                return query.OrderBy(x => x.Id).ToList();
            });
        }

        public Task<int> GetMessagesCountAsync()
        {
            return _database.InvokeAsync(database =>
                database.Messages.Count());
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
                    .Where(x => x.Id > id)
                    .OrderBy(x => x.Id)
                    .ToList());
        }

        /// <summary>
        /// Returns non-broken messages after the given message id and the last
        /// persisted message id, including broken messages, so history sync can
        /// advance without rereading skipped rows.
        /// </summary>
        public Task<(List<Message> Messages, long LastMessageId)> GetChatMessagesAfterAsync(
            long id)
        {
            return _database.InvokeAsync(database =>
            {
                var query = database.Messages.AsNoTracking().Where(x => x.Id > id);
                var lastMessageId = query
                    .OrderByDescending(x => x.Id)
                    .Select(x => (long?)x.Id)
                    .FirstOrDefault() ?? id;
                var messages = query
                    .Where(x => !x.IsBroken)
                    .OrderBy(x => x.Id)
                    .ToList();
                return (messages, lastMessageId);
            });
        }

        /// <summary>
        /// Flushes pending chunks and returns every persisted message, including messages
        /// before Compact messages. The returned messages are detached and can be imported
        /// into another session.
        /// </summary>
        public Task<List<Message>> GetMessagesSnapshotAsync(long? throughId = null)
        {
            return _database.InvokeAsync(database =>
            {
                FlushMessageChunks(database);
                var query = database.Messages.AsNoTracking();
                if (throughId is { } id)
                {
                    if (!query.Any(x => x.Id == id))
                    {
                        throw new InvalidOperationException(
                            $"Message {id} does not exist in the source session.");
                    }
                    query = query.Where(x => x.Id <= id);
                }
                return query.OrderBy(x => x.Id).ToList();
            });
        }

        /// <summary>
        /// Atomically inserts detached messages into this session without firing append
        /// events. Message IDs and ownership-bearing toolcall IDs are preserved.
        /// </summary>
        public Task ImportMessagesAsync(IReadOnlyList<Message> messages)
        {
            return _database.InvokeAsync(database =>
            {
                database.Messages.AddRange(messages);
                database.SaveChanges();
            });
        }

        public Task<List<string>> GetSystemPromptTextsAsync()
        {
            return _database.InvokeAsync(database => database.Messages
                .AsNoTracking()
                .Where(x =>
                    x.Kind == Message.MessageKind.System &&
                    !x.IsBroken &&
                    x.Content != null &&
                    x.Content != "")
                .OrderBy(x => x.Id)
                .Select(x => x.Content!)
                .ToList());
        }

        public Task<long?> GetLastCompactMessageIdAsync()
        {
            return _database.InvokeAsync(database => database.Messages
                .AsNoTracking()
                .Where(x => x.Kind == Message.MessageKind.Compact && !x.IsBroken)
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
                PublishMessageUpdated(message);
            });
        }

        public Task SetMessageUsageAsync(long id, MessageUsage usage)
        {
            return _database.InvokeAsync(database =>
            {
                var message = database.Messages.First(x => x.Id == id);
                message.Usage = usage;
                database.SaveChanges();
                PublishMessageUpdated(message);
            });
        }

        public Task SetMessagesBrokenAsync(long[] ids, bool isBroken)
        {
            if (ids.Length == 0)
            {
                return Task.CompletedTask;
            }

            return _database.InvokeAsync(database =>
            {
                var messages = database.Messages
                    .Where(x => ids.Contains(x.Id))
                    .ToList();
                foreach (var message in messages)
                {
                    message.IsBroken = isBroken;
                }
                database.SaveChanges();
                foreach (var message in messages)
                {
                    PublishMessageUpdated(message);
                }
            });
        }

        private void PublishMessageUpdated(Message message)
        {
            _events.Publish(new()
            {
                Kind = GlobalEvent.EventKind.MessageUpdated,
                SessionId = _file.SessionId,
                Message = message
            });
        }

        public Task FlushMessageChunksAsync()
        {
            return _database.InvokeAsync(FlushMessageChunks);
        }

        private void FlushMessageChunks(MessageContext database)
        {
            if (_pendingChunks.Count == 0)
            {
                return;
            }

            var chunks = _pendingChunks.ToList();
            var parentIds = chunks.Select(chunk => chunk.Parent).Distinct().ToArray();
            var parents = database.Messages
                .Where(message => parentIds.Contains(message.Id))
                .ToDictionary(message => message.Id);
            var pendingGroups = chunks
                .GroupBy(chunk => chunk.Parent)
                .ToArray();
            var updatedMessages = new List<Message>(pendingGroups.Length);
            foreach (var group in pendingGroups)
            {
                var parent = parents[group.Key];
                var content = new StringBuilder(parent.Content);
                var reasoning = new StringBuilder(parent.ReasoningContent);
                var toolCallArgs = new StringBuilder(parent.ToolCallFuncArgs);
                foreach (var chunk in group)
                {
                    content.Append(chunk.ChunkContent);
                    reasoning.Append(chunk.ChunkReasoningContent);
                    toolCallArgs.Append(chunk.ToolCallFunctionArgs);
                }

                parent.LastUpdatedAt = DateTime.UtcNow.ToBinary();
                parent.Content = content.ToString();
                parent.ReasoningContent = reasoning.ToString();
                parent.ToolCallFuncArgs = toolCallArgs.ToString();
                updatedMessages.Add(parent);
            }
            database.SaveChanges();
            _pendingChunks.RemoveRange(0, chunks.Count);
            foreach (var parent in updatedMessages)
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
