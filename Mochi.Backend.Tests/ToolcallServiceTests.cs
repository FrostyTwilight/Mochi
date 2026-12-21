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

        var result = (Message)(await new RunToolcallCommand(tools).Execute(
            [toolcallId], TextWriter.Null, cancellationToken))!;
        Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
        Assert.Equal(toolcallId, result.ToolCallId);
        Assert.Equal(ToolcallService.PlaceholderResult, result.Content);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync(toolcallId, cancellationToken));

        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-deny",
            ToolCallFuncName = "delete_file",
            ToolCallFuncArgs = "{}"
        });
        Assert.True(events.TryDequeue(out _));
        var denied = (Message)(await new DenyToolcallCommand(tools).Execute(
            ["call-deny"], TextWriter.Null, cancellationToken))!;
        Assert.Equal(Message.MessageKind.ToolcallResult, denied.Kind);
        Assert.Equal("call-deny", denied.ToolCallId);
        Assert.Equal(ToolcallService.DeniedResult, denied.Content);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.DenyAsync("call-deny", cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync("missing", cancellationToken));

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
        var first = await tools.RunAsync("call-reused", cancellationToken);

        events.Clear();
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-reused",
            ToolCallFuncName = "second"
        });
        Assert.True(events.TryDequeue(out var secondEvent));
        var secondResult = await tools.RunAsync("call-reused", cancellationToken);

        Assert.True(secondResult.Id > secondEvent.Message!.Id);
        Assert.True(first.Id < secondEvent.Message.Id);
        Assert.NotEqual(first.Id, secondResult.Id);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
