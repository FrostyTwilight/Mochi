using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class MessageEditTests
{
    [Fact]
    public async Task DeleteMessagesFromRewindsHistoryAndAllowsAnotherPrompt()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        Assert.Equal(1, (await backend.SendAsync("CreateSession"))
            .GetProperty("ok").GetInt32());
        await backend.SendAsync("UserAsk", "old question");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);
        var messages = await GetMessagesAsync(backend);
        var oldUser = Assert.Single(messages, message =>
            message.Kind == Message.MessageKind.User &&
            message.Content == "old question");

        var response = await backend.SendAsync(
            "DeleteMessagesFrom", oldUser.Id.ToString());

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        Assert.True(response.GetProperty("result").GetInt32() > 0);
        Assert.DoesNotContain(await GetMessagesAsync(backend),
            message => message.Id >= oldUser.Id);

        await backend.SendAsync("UserAsk", "new question");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("new question", model.RequestBodies[1]);
        Assert.DoesNotContain("old question", model.RequestBodies[1]);
    }

    [Fact]
    public async Task DeleteMessagesFromClearsTheInputLimitInvalidFlag()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");
        model.FailNextRequestWithInputLimit();
        await backend.SendAsync("UserAsk", "too long");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFailed,
            cancellationToken);
        Assert.True(await IsInvalidAsync(backend));
        var tooLong = Assert.Single(await GetMessagesAsync(backend),
            message => message.Kind == Message.MessageKind.User &&
                message.Content == "too long");

        var response = await backend.SendAsync(
            "DeleteMessagesFrom", tooLong.Id.ToString());

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        Assert.False(await IsInvalidAsync(backend));
        await backend.SendAsync("UserAsk", "short again");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task DeleteMessagesFromRejectsARunningChatFrame()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.StreamDelay = TimeSpan.FromSeconds(2);
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");
        await backend.SendAsync("UserAsk", "hello");
        var user = Assert.Single(await GetMessagesAsync(backend),
            message => message.Kind == Message.MessageKind.User);

        var response = await backend.SendAsync(
            "DeleteMessagesFrom", user.Id.ToString());

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Contains("frame", response.GetProperty("error")
            .GetProperty("Message").GetString(),
            StringComparison.OrdinalIgnoreCase);
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);
        Assert.Contains(await GetMessagesAsync(backend),
            message => message.Id == user.Id);
    }

    private static async Task<Message[]> GetMessagesAsync(BackendProcess backend)
    {
        var response = await backend.SendAsync("GetMessages", "0", "100");
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").Deserialize<Message[]>()!;
    }

    private static async Task<bool> IsInvalidAsync(BackendProcess backend)
    {
        var response = await backend.SendAsync("GetMetadata");
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetProperty("IsInvalid").GetBoolean();
    }

    private static async Task WaitForEventAsync(BackendProcess backend,
        GlobalEvent.EventKind kind, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var events = await backend.DrainEventsAsync();
            if (events.Any(x =>
                    x.GetProperty("Kind").GetInt32() == (int)kind))
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    "The expected backend event was not observed in time.");
            }
            await Task.Delay(25, cancellationToken);
        }
    }
}
