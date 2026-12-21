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
        services.Configure<MochiConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<GlobalEventService>();
        services.AddScoped<SessionFileService>();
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
        var toolcallId = initial.Single(x => x.Kind == Message.MessageKind.Toolcall).Id;

        var last = await messages.GetLastMessagesAsync(0, 10);
        last.Single(x => x.Kind == Message.MessageKind.Toolcall).Content = "changed by last";
        var byId = await messages.GetMessageByIdAsync(userId);
        byId.Content = "changed by id";
        var toolcall = await messages.GetToolcallAsync("call-read");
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

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
