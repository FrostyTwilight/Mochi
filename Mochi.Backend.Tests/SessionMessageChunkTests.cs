using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Tests;

public sealed class SessionMessageChunkTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private ServiceProvider CreateProvider(double autoFlushChunkTime = 60)
    {
        var services = new ServiceCollection();
        services.Configure<BackendConfig>(config =>
        {
            config.DataRoot = _workspace.DataRoot;
            config.AutoFlushChunkTime = autoFlushChunkTime;
        });
        var output = new TestEventOutput();
        services.AddSingleton(output);
        services.AddSingleton(output.Output);
        services.AddSingleton<GlobalEventService>();
        services.AddSingleton<SessionCatalogService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        services.AddScoped<SessionMessageManagerService>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task ChunksAreTrackedInMemoryUntilFlush()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var events = provider.GetRequiredService<TestEventOutput>();
        var parent = new Message
        {
            Kind = Message.MessageKind.Assistant,
            ContentKind = Message.MessageContentKind.Text,
            Content = "start"
        };
        await messages.AppendMessageAsync(parent);
        Assert.True(events.TryDequeue(out _));

        await messages.AppendMessageChunkAsync(new MessageContentChunk
        {
            Parent = parent.Id,
            ChunkContent = " one",
            ChunkReasoningContent = " think",
            ToolCallFunctionArgs = "{\"a\":"
        });
        await messages.AppendMessageChunkAsync(new MessageContentChunk
        {
            Parent = parent.Id,
            ChunkContent = " two",
            ChunkReasoningContent = " more",
            ToolCallFunctionArgs = "1}"
        });

        Assert.True(events.TryDequeue(out var first));
        Assert.Equal(GlobalEvent.EventKind.MessageChunkAppended, first.Kind);
        Assert.Equal(1, first.Chunk!.Id);
        Assert.True(events.TryDequeue(out var second));
        Assert.Equal(GlobalEvent.EventKind.MessageChunkAppended, second.Kind);
        Assert.Equal(2, second.Chunk!.Id);

        var beforeFlush = await messages.GetMessageByIdAsync(parent.Id);
        Assert.Equal("start", beforeFlush.Content);
        Assert.Null(beforeFlush.ReasoningContent);
        Assert.Null(beforeFlush.ToolCallFuncArgs);
        await AssertNoChunkTableAsync(messages);

        await messages.FlushMessageChunksAsync();

        var afterFlush = await messages.GetMessageByIdAsync(parent.Id);
        Assert.Equal("start one two", afterFlush.Content);
        Assert.Equal(" think more", afterFlush.ReasoningContent);
        Assert.Equal("{\"a\":1}", afterFlush.ToolCallFuncArgs);
        Assert.True(events.TryDequeue(out var flushed));
        Assert.Equal(GlobalEvent.EventKind.MessageChunkFlushed, flushed.Kind);
        Assert.Equal("start one two", flushed.Message!.Content);

        await messages.FlushMessageChunksAsync();
        Assert.Equal("start one two",
            (await messages.GetMessageByIdAsync(parent.Id)).Content);
        Assert.False(events.TryDequeue(out _));
    }

    [Fact]
    public async Task AppendingMessageFlushesPendingChunksFirst()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var events = provider.GetRequiredService<TestEventOutput>();
        var parent = new Message
        {
            Kind = Message.MessageKind.Assistant,
            ContentKind = Message.MessageContentKind.Text
        };
        await messages.AppendMessageAsync(parent);
        Assert.True(events.TryDequeue(out _));
        await messages.AppendMessageChunkAsync(new MessageContentChunk
        {
            Parent = parent.Id,
            ChunkContent = "reply"
        });
        Assert.True(events.TryDequeue(out _));

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "next"
        });

        Assert.True(events.TryDequeue(out var flushed));
        Assert.Equal(GlobalEvent.EventKind.MessageChunkFlushed, flushed.Kind);
        Assert.Equal("reply", flushed.Message!.Content);
        Assert.True(events.TryDequeue(out var appended));
        Assert.Equal(GlobalEvent.EventKind.MessageAppended, appended.Kind);
        Assert.Equal("reply",
            (await messages.GetMessageByIdAsync(parent.Id)).Content);
    }

    [Fact]
    public async Task ExpiredAutoFlushIntervalFlushesAfterAppendingChunk()
    {
        await using var provider = CreateProvider(autoFlushChunkTime: 0);
        var messages = OpenSession(provider);
        var events = provider.GetRequiredService<TestEventOutput>();
        var parent = new Message
        {
            Kind = Message.MessageKind.Assistant,
            ContentKind = Message.MessageContentKind.Text
        };
        await messages.AppendMessageAsync(parent);
        Assert.True(events.TryDequeue(out _));

        await messages.AppendMessageChunkAsync(new MessageContentChunk
        {
            Parent = parent.Id,
            ChunkContent = "reply"
        });

        Assert.True(events.TryDequeue(out var appended));
        Assert.Equal(GlobalEvent.EventKind.MessageChunkAppended, appended.Kind);
        Assert.True(events.TryDequeue(out var flushed));
        Assert.Equal(GlobalEvent.EventKind.MessageChunkFlushed, flushed.Kind);
        Assert.Equal("reply",
            (await messages.GetMessageByIdAsync(parent.Id)).Content);
    }

    private async Task AssertNoChunkTableAsync(SessionMessageManagerService messages)
    {
        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_workspace.DataRoot, "sessions",
                messages.SessionId, "messages.db"),
            Pooling = false
        }.ToString();
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'Chunks'";
        Assert.Equal(0L,
            (long)(await command.ExecuteScalarAsync(cancellationToken))!);
    }

    private static SessionMessageManagerService OpenSession(ServiceProvider provider)
    {
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        return provider.GetRequiredService<SessionMessageManagerService>();
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
