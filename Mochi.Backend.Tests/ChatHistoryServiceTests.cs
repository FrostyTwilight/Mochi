using DeepSeek.Chat;
using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Tests;

public sealed class ChatHistoryServiceTests : IDisposable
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
        services.AddScoped<ChatHistoryService>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task UnpairedToolcallReturnsNullUntilResultIsAppended()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var history = provider.GetRequiredService<ChatHistoryService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "What is the weather?"
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "Let me check."
        });
        var toolcall = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-weather",
            ToolCallType = "function",
            ToolCallFuncName = "get_weather",
            ToolCallFuncArgs = "{}"
        };
        await messages.AppendMessageAsync(toolcall);

        Assert.Null(await history.SyncAsync());
        Assert.Null(await history.SyncAsync());

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = toolcall.ToolCallId,
            Content = "Sunny"
        });
        var chatMessages = await history.SyncAsync();

        Assert.NotNull(chatMessages);
        Assert.Equal(["user", "assistant", "tool"],
            chatMessages.Select(x => x.Role));
        var call = Assert.Single(chatMessages[1].ToolCalls!);
        Assert.Equal(ToolcallIds.GetProviderId(toolcall.ToolCallId!), call.Id);
        Assert.Equal(call.Id, chatMessages[2].ToolCallId);
    }

    [Fact]
    public async Task PendingToolcallsAreTrackedAcrossSyncs()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var history = provider.GetRequiredService<ChatHistoryService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "Let me check both."
        });
        var first = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-weather",
            ToolCallType = "function",
            ToolCallFuncName = "get_weather",
            ToolCallFuncArgs = "{}"
        };
        var second = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-time",
            ToolCallType = "function",
            ToolCallFuncName = "get_time",
            ToolCallFuncArgs = "{}"
        };
        await messages.AppendMessageAsync(first);
        await messages.AppendMessageAsync(second);
        Assert.Null(await history.SyncAsync());

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = first.ToolCallId,
            Content = "Sunny"
        });
        Assert.Null(await history.SyncAsync());
        Assert.Null(await history.SyncAsync());

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = second.ToolCallId,
            Content = "Noon"
        });
        var chatMessages = await history.SyncAsync();

        Assert.NotNull(chatMessages);
        Assert.Equal(["assistant", "tool", "tool"],
            chatMessages.Select(x => x.Role));
        Assert.Equal(ToolcallIds.GetProviderId(first.ToolCallId!),
            chatMessages[1].ToolCallId);
        Assert.Equal(ToolcallIds.GetProviderId(second.ToolCallId!),
            chatMessages[2].ToolCallId);
    }

    [Fact]
    public async Task InterjectedUserTextStaysAfterOutOfOrderToolResults()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var history = provider.GetRequiredService<ChatHistoryService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "question"
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "Let me check both."
        });
        var first = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-first",
            ToolCallType = "function",
            ToolCallFuncName = "first",
            ToolCallFuncArgs = "{}"
        };
        var second = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-second",
            ToolCallType = "function",
            ToolCallFuncName = "second",
            ToolCallFuncArgs = "{}"
        };
        await messages.AppendMessageAsync(first);
        await messages.AppendMessageAsync(second);
        Assert.Null(await history.SyncAsync());

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = second.ToolCallId,
            Content = "second result"
        });
        Assert.Null(await history.SyncAsync());
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "interjection"
        });
        Assert.Null(await history.SyncAsync());

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = first.ToolCallId,
            Content = "first result"
        });
        var chatMessages = await history.SyncAsync();

        Assert.NotNull(chatMessages);
        Assert.Equal(["user", "assistant", "tool", "tool", "user"],
            chatMessages.Select(message => message.Role));
        Assert.Equal(
            [ToolcallIds.GetProviderId(first.ToolCallId!),
                ToolcallIds.GetProviderId(second.ToolCallId!)],
            chatMessages.Skip(2).Take(2).Select(message => message.ToolCallId));
        var interjection = Assert.IsType<ChatTextContentPart>(
            Assert.Single(chatMessages[4].Content!.Parts!));
        Assert.Equal("interjection", interjection.Text);
    }

    [Fact]
    public async Task ToolcallResultWithoutMatchingCallReturnsNull()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var history = provider.GetRequiredService<ChatHistoryService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "No toolcall."
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = ToolcallIds.Create("call-weather"),
            Content = "Sunny"
        });

        Assert.Null(await history.SyncAsync());
        Assert.Null(await history.SyncAsync());
    }

    [Fact]
    public async Task DuplicateToolcallResultReturnsNull()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var history = provider.GetRequiredService<ChatHistoryService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "Let me check."
        });
        var toolcall = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-weather",
            ToolCallType = "function",
            ToolCallFuncName = "get_weather",
            ToolCallFuncArgs = "{}"
        };
        await messages.AppendMessageAsync(toolcall);
        for (var i = 0; i < 2; i++)
        {
            await messages.AppendMessageAsync(new Message
            {
                Kind = Message.MessageKind.ToolcallResult,
                ToolCallId = toolcall.ToolCallId,
                Content = "Sunny"
            });
        }

        Assert.Null(await history.SyncAsync());
        Assert.Null(await history.SyncAsync());
    }

    [Fact]
    public async Task BrokenMessagesAreSkippedWhenSyncingHistory()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var history = provider.GetRequiredService<ChatHistoryService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "first"
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "partial",
            IsBroken = true
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "second"
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "complete"
        });

        var chatMessages = await history.SyncAsync();

        Assert.NotNull(chatMessages);
        Assert.Equal(["user", "assistant"], chatMessages.Select(x => x.Role));

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.User,
            Content = "third"
        });
        var nextMessages = await history.SyncAsync();

        Assert.NotNull(nextMessages);
        Assert.Equal(["user", "assistant", "user"],
            nextMessages.Select(x => x.Role));
    }

    [Fact]
    public async Task CompactMessageDiscardsUnpairedEarlierToolcalls()
    {
        await using var provider = CreateProvider();
        var messages = OpenSession(provider);
        var history = provider.GetRequiredService<ChatHistoryService>();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "Let me check."
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-weather",
            ToolCallType = "function",
            ToolCallFuncName = "get_weather",
            ToolCallFuncArgs = "{}"
        });
        Assert.Null(await history.SyncAsync());
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Compact,
            Content = "Earlier conversation summary."
        });

        var chatMessages = await history.SyncAsync();

        Assert.NotNull(chatMessages);
        var compact = Assert.Single(chatMessages);
        Assert.Equal("system", compact.Role);
        Assert.NotNull(compact.Content);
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
