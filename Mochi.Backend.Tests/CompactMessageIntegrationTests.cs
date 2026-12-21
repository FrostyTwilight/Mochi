using System.Text.Json;
using Mochi.Protocol.Events;

namespace Mochi.Backend.Tests;

public sealed class CompactMessageIntegrationTests
{
    [Fact]
    public async Task FirstChatBuildStartsFromLastCompactMessage()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Garden planning");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        Assert.Equal(1, (await backend.SendAsync("CreateSession"))
            .GetProperty("ok").GetInt32());
        await backend.SendAsync("AddSystemText", "old system");
        await backend.SendAsync("AddUserText", "old user");
        await backend.SendAsync("AddCompactText", "first compact");
        await backend.SendAsync("AddUserText", "between compacts");
        await backend.SendAsync("AddCompactText", "last compact");
        await backend.SendAsync("AddUserText", "after compact");

        Assert.Equal(1, (await backend.SendAsync("UserAsk", "current question"))
            .GetProperty("ok").GetInt32());
        await WaitForChatFrameFinishedAsync(backend, cancellationToken);

        Assert.Equal(1, model.RequestCount);
        var body = model.RequestBodies[0];
        Assert.Contains("last compact", body);
        Assert.Contains("after compact", body);
        Assert.Contains("current question", body);
        Assert.DoesNotContain("old system", body);
        Assert.DoesNotContain("old user", body);
        Assert.DoesNotContain("first compact", body);
        Assert.DoesNotContain("between compacts", body);

        using var document = JsonDocument.Parse(body);
        var messages = document.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("last compact", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
    }

    [Fact]
    public async Task NewCompactMessageDiscardsExistingChatMessages()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");

        await backend.SendAsync("UserAsk", "first question");
        await WaitForChatFrameFinishedAsync(backend, cancellationToken);
        await backend.SendAsync("AddCompactText", "compact summary");
        await backend.SendAsync("UserAsk", "second question");
        await WaitForChatFrameFinishedAsync(backend, cancellationToken);

        Assert.Equal(2, model.RequestCount);
        var body = model.RequestBodies[1];
        Assert.Contains("compact summary", body);
        Assert.Contains("second question", body);
        Assert.DoesNotContain("first question", body);
        Assert.DoesNotContain("Here is a reply.", body);

        using var document = JsonDocument.Parse(body);
        var messages = document.RootElement.GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("compact summary", messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
    }

    private static async Task WaitForChatFrameFinishedAsync(BackendProcess backend,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var response = await backend.SendAsync("QueryGlobalEvents", "100");
            Assert.Equal(1, response.GetProperty("ok").GetInt32());
            if (response.GetProperty("result").EnumerateArray().Any(x =>
                    x.GetProperty("Kind").GetInt32() ==
                        (int)GlobalEvent.EventKind.ChatFrameFinished))
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("The expected chat frame did not finish in time.");
            }
            await Task.Delay(25, cancellationToken);
        }
    }
}
