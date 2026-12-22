using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Tests;

public sealed class SessionMessageQueryTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.Configure<BackendConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<BackendOutputService>();
        services.AddSingleton<GlobalEventService>();
        services.AddSingleton<SessionCatalogService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        services.AddScoped<SessionMessageManagerService>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task ReadonlyQueriesDoNotTrackReturnedMessages()
    {
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "user"
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-read",
            Content = "toolcall"
        });
        var initial = await messages.GetLastMessagesAsync(0, 10);
        var userId = initial.Single(x => x.Kind == Message.MessageKind.User).Id;
        var toolcallMessage = initial.Single(
            x => x.Kind == Message.MessageKind.Toolcall);
        var toolcallId = toolcallMessage.Id;

        var last = await messages.GetLastMessagesAsync(0, 10);
        last.Single(x => x.Kind == Message.MessageKind.Toolcall).Content = "changed by last";
        var byId = await messages.GetMessageByIdAsync(userId);
        byId.Content = "changed by id";
        var toolcall = await messages.GetToolcallAsync(toolcallMessage.ToolCallId!);
        Assert.NotNull(toolcall);
        toolcall.Content = "changed by toolcall";
        var after = await messages.GetMessagesAfterAsync(0);
        after.Single(x => x.Id == userId).Content = "changed after";

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "trigger save"
        });

        var reread = await messages.GetMessagesAfterAsync(0);
        Assert.Equal("user", reread.Single(x => x.Id == userId).Content);
        Assert.Equal("toolcall", reread.Single(x => x.Id == toolcallId).Content);
    }

    [Fact]
    public async Task ChatHistoryQuerySkipsBrokenMessagesAndAdvancesThroughSkippedRows()
    {
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();

        var first = new Message { Kind = Message.MessageKind.User, Content = "first" };
        await messages.AppendMessageAsync(first);
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "broken",
            IsBroken = true
        });
        var last = new Message { Kind = Message.MessageKind.User, Content = "last" };
        await messages.AppendMessageAsync(last);
        var trailingBroken = new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "trailing broken",
            IsBroken = true
        };
        await messages.AppendMessageAsync(trailingBroken);

        var (batch, lastMessageId) = await messages.GetChatMessagesAfterAsync(0);
        Assert.Equal([first.Id, last.Id], batch.Select(message => message.Id));
        Assert.Equal(trailingBroken.Id, lastMessageId);

        (batch, lastMessageId) = await messages.GetChatMessagesAfterAsync(lastMessageId);
        Assert.Empty(batch);
        Assert.Equal(trailingBroken.Id, lastMessageId);
    }

    [Fact]
    public async Task ExistingMessageDatabaseGetsFinishReasonColumnAndIndex()
    {
        var sessionId = Guid.NewGuid().ToString("N");
        var firstProvider = CreateProvider();
        var file = firstProvider.GetRequiredService<SessionFileService>();
        file.SetId(sessionId);
        var messages = firstProvider.GetRequiredService<SessionMessageManagerService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "existing"
        });
        await firstProvider.DisposeAsync();

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_workspace.DataRoot, "sessions",
                sessionId, "messages.db"),
            Pooling = false
        }.ToString();
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "DROP INDEX IX_Messages_Kind_Id; " +
                "ALTER TABLE Messages DROP COLUMN FinishReason; " +
                "ALTER TABLE Messages DROP COLUMN Usage;";
            command.ExecuteNonQuery();
        }

        await using var reopenedProvider = CreateProvider();
        var reopenedFile = reopenedProvider.GetRequiredService<SessionFileService>();
        reopenedFile.SetId(sessionId);
        var reopenedMessages =
            reopenedProvider.GetRequiredService<SessionMessageManagerService>();
        var existing = Assert.Single(await reopenedMessages.GetMessagesAfterAsync(0));
        Assert.Null(existing.FinishReason);
        Assert.Null(existing.Usage);

        using var verifyConnection = new SqliteConnection(connectionString);
        verifyConnection.Open();
        using var verifyColumn = verifyConnection.CreateCommand();
        verifyColumn.CommandText =
            "SELECT COUNT(*) FROM pragma_table_info('Messages') " +
            "WHERE name = 'FinishReason'";
        Assert.Equal(1L, (long)verifyColumn.ExecuteScalar()!);
        using var verifyUsageColumn = verifyConnection.CreateCommand();
        verifyUsageColumn.CommandText =
            "SELECT COUNT(*) FROM pragma_table_info('Messages') " +
            "WHERE name = 'Usage'";
        Assert.Equal(1L, (long)verifyUsageColumn.ExecuteScalar()!);
        using var verifyIndex = verifyConnection.CreateCommand();
        verifyIndex.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' " +
            "AND name = 'IX_Messages_Kind_Id'";
        Assert.Equal(1L, (long)verifyIndex.ExecuteScalar()!);
    }

    [Fact]
    public async Task ExistingIsDeletedColumnIsDropped()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var sessionId = Guid.NewGuid().ToString("N");
        var firstProvider = CreateProvider();
        var file = firstProvider.GetRequiredService<SessionFileService>();
        file.SetId(sessionId);
        var messages = firstProvider.GetRequiredService<SessionMessageManagerService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "existing"
        });
        await firstProvider.DisposeAsync();

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_workspace.DataRoot, "sessions",
                sessionId, "messages.db"),
            Pooling = false
        }.ToString();
        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "ALTER TABLE Messages ADD COLUMN IsDeleted INTEGER NOT NULL DEFAULT 0;";
            command.ExecuteNonQuery();
        }

        await using var reopenedProvider = CreateProvider();
        var reopenedFile = reopenedProvider.GetRequiredService<SessionFileService>();
        reopenedFile.SetId(sessionId);
        var reopenedMessages =
            reopenedProvider.GetRequiredService<SessionMessageManagerService>();
        await reopenedMessages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "after migration"
        });
        Assert.Equal(2, (await reopenedMessages.GetMessagesAfterAsync(0)).Count);

        using var verifyConnection = new SqliteConnection(connectionString);
        await verifyConnection.OpenAsync(cancellationToken);
        await using var verifyColumn = verifyConnection.CreateCommand();
        verifyColumn.CommandText =
            "SELECT COUNT(*) FROM pragma_table_info('Messages') WHERE name = 'IsDeleted'";
        Assert.Equal(0L, (long)(await verifyColumn.ExecuteScalarAsync(cancellationToken))!);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
