using Mochi.Protocol.Events;
using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class SessionInvalidationIntegrationTests
{
    [Fact]
    public async Task InputLimitMarksSessionInvalidAndCompactRecoversIt()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        var sessionId = (await backend.SendAsync("CreateSession"))
            .GetProperty("result").GetString()!;
        model.FailNextRequestWithInputLimit();

        Assert.Equal(1, (await backend.SendAsync("UserAsk", "too long"))
            .GetProperty("ok").GetInt32());
        await WaitForGlobalEventAsync(backend,
            GlobalEvent.EventKind.ChatFrameFailed, cancellationToken);

        Assert.True(await IsInvalidAsync(backend));
        Assert.Equal(1, model.RequestCount);
        var messageCount = await GetMessageCountAsync(backend);

        var blockedFrame = await backend.SendAsync("QueueRunFrame");
        Assert.Equal(0, blockedFrame.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            blockedFrame.GetProperty("error").GetProperty("Type").GetString());
        Assert.Contains("AddCompactText",
            blockedFrame.GetProperty("error").GetProperty("Message").GetString());
        Assert.Equal(messageCount, await GetMessageCountAsync(backend));

        var blockedAsk = await backend.SendAsync("UserAsk", "again");
        Assert.Equal(0, blockedAsk.GetProperty("ok").GetInt32());
        Assert.Equal(messageCount, await GetMessageCountAsync(backend));
        Assert.Equal(1, model.RequestCount);

        var metadataResponse = await backend.SendAsync("GetMetadata");
        var metadata = JsonSerializer.Deserialize<SessionMetadata>(
            metadataResponse.GetProperty("result").GetRawText())!;
        metadata.IsInvalid = false;
        var setResponse = await backend.SendAsync(
            "SetMetadata", JsonSerializer.Serialize(metadata));
        Assert.Equal(1, setResponse.GetProperty("ok").GetInt32());
        Assert.True(setResponse.GetProperty("result")
            .GetProperty("IsInvalid").GetBoolean());
        var listed = Assert.Single((await backend.SendAsync("QuerySessions"))
            .GetProperty("result").EnumerateArray());
        Assert.True(listed.GetProperty("IsInvalid").GetBoolean());

        await backend.StopAsync();
        await using var reopened = BackendProcess.Start(workspace, model.BaseUrl);
        Assert.Equal(1, (await reopened.SendAsync("OpenSession", sessionId))
            .GetProperty("ok").GetInt32());
        Assert.True(await IsInvalidAsync(reopened));
        Assert.Equal(0, (await reopened.SendAsync("QueueRunFrame"))
            .GetProperty("ok").GetInt32());
        Assert.Equal(1, model.RequestCount);

        Assert.Equal(1, (await reopened.SendAsync(
                "AddCompactText", "Summary of the long input"))
            .GetProperty("ok").GetInt32());
        Assert.False(await IsInvalidAsync(reopened));
        var recovered = Assert.Single((await reopened.SendAsync("QuerySessions"))
            .GetProperty("result").EnumerateArray());
        Assert.False(recovered.GetProperty("IsInvalid").GetBoolean());

        Assert.Equal(1, (await reopened.SendAsync("QueueRunFrame"))
            .GetProperty("ok").GetInt32());
        await WaitForGlobalEventAsync(reopened,
            GlobalEvent.EventKind.ChatFrameFinished, cancellationToken);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("Summary of the long input", model.RequestBodies[1]);
        Assert.DoesNotContain("too long", model.RequestBodies[1]);
        Assert.False(await IsInvalidAsync(reopened));
    }

    private static async Task<bool> IsInvalidAsync(BackendProcess backend)
    {
        var response = await backend.SendAsync("GetMetadata");
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetProperty("IsInvalid").GetBoolean();
    }

    private static async Task<int> GetMessageCountAsync(BackendProcess backend)
    {
        var response = await backend.SendAsync("GetMessagesCount");
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetInt32();
    }

    private static async Task WaitForGlobalEventAsync(BackendProcess backend,
        GlobalEvent.EventKind kind, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var response = await backend.SendAsync("QueryGlobalEvents", "100");
            Assert.Equal(1, response.GetProperty("ok").GetInt32());
            if (response.GetProperty("result").EnumerateArray().Any(x =>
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
