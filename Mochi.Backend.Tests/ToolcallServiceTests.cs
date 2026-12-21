using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Commands.Sessions;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Tests;

public sealed class ToolcallServiceTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.Configure<MochiConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<BackendOutputService>();
        services.AddSingleton<GlobalEventService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMessageManagerService>();
        services.AddScoped<ToolcallService>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task RunAndDenyAppendToolcallResultsAndRejectDuplicates()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var events = provider.GetRequiredService<GlobalEventService>();
        var tools = provider.GetRequiredService<ToolcallService>();

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-run",
            ToolCallFuncName = "get_weather",
            ToolCallFuncArgs = "{}"
        });
        Assert.True(events.TryDequeue(out var toolcallEvent));
        Assert.Equal(GlobalEvent.EventKind.MessageAppended, toolcallEvent.Kind);
        Assert.Equal(file.SessionId, toolcallEvent.SessionId);
        var toolcallId = toolcallEvent.Message!.ToolCallId!;

        var result = Assert.Single((Message[])(await new RunToolcallCommand(tools).Execute(
            [toolcallId], TextWriter.Null, cancellationToken))!);
        Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
        Assert.Equal(toolcallId, result.ToolCallId);
        Assert.Equal(ToolcallService.PlaceholderResult, result.Content);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync([toolcallId], cancellationToken));

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-deny",
            ToolCallFuncName = "delete_file",
            ToolCallFuncArgs = "{}"
        });
        Assert.True(events.TryDequeue(out _));
        var denied = Assert.Single((Message[])(await new DenyToolcallCommand(tools).Execute(
            ["call-deny"], TextWriter.Null, cancellationToken))!);
        Assert.Equal(Message.MessageKind.ToolcallResult, denied.Kind);
        Assert.Equal("call-deny", denied.ToolCallId);
        Assert.Equal(ToolcallService.DeniedResult, denied.Content);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.DenyAsync(["call-deny"], cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync(["missing"], cancellationToken));

        Assert.Equal(4, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task ReusedToolcallIdsResolveTheLatestUnresolvedCall()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var events = provider.GetRequiredService<GlobalEventService>();
        var tools = provider.GetRequiredService<ToolcallService>();

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-reused",
            ToolCallFuncName = "first"
        });
        var first = Assert.Single(await tools.RunAsync(
            ["call-reused"], cancellationToken));

        events.Clear();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-reused",
            ToolCallFuncName = "second"
        });
        Assert.True(events.TryDequeue(out var secondEvent));
        var secondResult = Assert.Single(await tools.RunAsync(
            ["call-reused"], cancellationToken));

        Assert.True(secondResult.Id > secondEvent.Message!.Id);
        Assert.True(first.Id < secondEvent.Message.Id);
        Assert.NotEqual(first.Id, secondResult.Id);
    }

    [Fact]
    public async Task BatchRunAndDenyProcessMultipleToolcallsInArgumentOrder()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var tools = provider.GetRequiredService<ToolcallService>();
        string[] toolCallIds =
            ["run-1", "run-2", "run-3", "deny-1", "deny-2", "deny-3"];
        foreach (var toolCallId in toolCallIds)
        {
            await AppendToolcallAsync(messages, toolCallId);
        }

        var runResults = (Message[])(await new RunToolcallCommand(tools).Execute(
            ["run-1", "run-2"], TextWriter.Null, cancellationToken))!;
        Assert.Equal(["run-1", "run-2"], runResults.Select(x => x.ToolCallId));
        Assert.All(runResults, result =>
        {
            Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
            Assert.Equal(ToolcallService.PlaceholderResult, result.Content);
        });

        var denyResults = (Message[])(await new DenyToolcallCommand(tools).Execute(
            ["deny-1", "deny-2"], TextWriter.Null, cancellationToken))!;
        Assert.Equal(["deny-1", "deny-2"], denyResults.Select(x => x.ToolCallId));
        Assert.All(denyResults, result =>
        {
            Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
            Assert.Equal(ToolcallService.DeniedResult, result.Content);
        });

        var messageCount = await messages.GetMessagesCountAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync(["run-3", "missing"], cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.DenyAsync(["deny-3", "deny-3"], cancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(
            () => tools.RunAsync([], cancellationToken));
        Assert.Equal(messageCount, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task BatchRunAppendsNoResultsWhenAnExecutionFails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        await AppendToolcallAsync(messages, "run-ok");
        await AppendToolcallAsync(messages, "run-fail");
        var tools = new FailingToolcallService(messages);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync(["run-ok", "run-fail"], cancellationToken));

        Assert.False(await messages.HasToolcallResultAsync("run-ok", 0));
        Assert.False(await messages.HasToolcallResultAsync("run-fail", 0));
        Assert.Equal(2, await messages.GetMessagesCountAsync());
    }

    private static Task AppendToolcallAsync(SessionMessageManagerService messages,
        string toolCallId)
    {
        return messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = toolCallId,
            ToolCallFuncName = "test",
            ToolCallFuncArgs = "{}"
        });
    }

    private sealed class FailingToolcallService(
        SessionMessageManagerService messages) : ToolcallService(messages)
    {
        protected override Task<string> ExecuteAsync(Message toolcall,
            CancellationToken cancellationToken = default)
        {
            if (toolcall.ToolCallId == "run-fail")
            {
                throw new InvalidOperationException("Tool execution failed.");
            }
            return base.ExecuteAsync(toolcall, cancellationToken);
        }
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
