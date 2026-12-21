using System.Text.Json;
using Mochi.Protocol.Events;

namespace Mochi.Backend.Tests;

public sealed class GlobalEventIntegrationTests
{
    [Fact]
    public async Task MessageAndSessionEventsStreamAcrossSessionSwitch()
    {
        using var workspace = new TestWorkspace();
        await using var backend = BackendProcess.Start(workspace);
        var firstSession = GetSessionId(await backend.SendAsync("CreateSession"));
        Assert.Equal(1, (await backend.SendAsync("AddUserText", "first message"))
            .GetProperty("ok").GetInt32());
        var secondSession = GetSessionId(await backend.SendAsync("CreateSession"));

        var events = await backend.DrainEventsAsync();
        Assert.Equal(new[]
        {
            (int)GlobalEvent.EventKind.SessionLoaded,
            (int)GlobalEvent.EventKind.MessageAppended,
            (int)GlobalEvent.EventKind.SessionLoaded
        }, events.Select(x => x.GetProperty("Kind").GetInt32()));
        Assert.Equal(firstSession, events[0].GetProperty("SessionId").GetString());
        Assert.Equal(firstSession, events[1].GetProperty("SessionId").GetString());
        Assert.Equal("first message",
            events[1].GetProperty("Message").GetProperty("Content").GetString());
        Assert.Equal(secondSession, events[2].GetProperty("SessionId").GetString());
    }

    private static string GetSessionId(JsonElement response)
    {
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetString()
            ?? throw new InvalidOperationException("The backend returned no session id.");
    }
}
