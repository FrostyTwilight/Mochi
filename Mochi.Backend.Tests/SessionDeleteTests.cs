using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class SessionDeleteTests
{
    [Fact]
    public async Task DeleteSessionRemovesAnotherSessionsDataAndCatalogEntry()
    {
        using var workspace = new TestWorkspace();
        await using var backend = BackendProcess.Start(workspace);
        var deletedId = GetSessionId(await backend.SendAsync("CreateSession"));
        await backend.SendAsync("AddUserText", "delete me");
        var keptId = GetSessionId(await backend.SendAsync("CreateSession"));

        var response = await backend.SendAsync("DeleteSession", deletedId);

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        Assert.True(response.GetProperty("result").GetBoolean());
        Assert.False(Directory.Exists(Path.Combine(
            workspace.DataRoot, "sessions", deletedId)));
        var sessions = (await backend.SendAsync("QuerySessions"))
            .GetProperty("result").EnumerateArray()
            .Select(x => x.Deserialize<SessionMetadata>()!)
            .ToArray();
        Assert.DoesNotContain(sessions, x => x.SessionId == deletedId);
        Assert.Contains(sessions, x => x.SessionId == keptId);
        Assert.Equal(keptId, (await backend.SendAsync("GetSessionId"))
            .GetProperty("result").GetString());
    }

    [Fact]
    public async Task DeleteSessionRejectsTheCurrentlyOpenSession()
    {
        using var workspace = new TestWorkspace();
        await using var backend = BackendProcess.Start(workspace);
        var sessionId = GetSessionId(await backend.SendAsync("CreateSession"));

        var response = await backend.SendAsync("DeleteSession", sessionId);

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Contains("Close the session",
            response.GetProperty("error").GetProperty("Message").GetString());
        Assert.True(Directory.Exists(Path.Combine(
            workspace.DataRoot, "sessions", sessionId)));
    }

    [Fact]
    public async Task DeleteSessionRejectsASessionLockedByAnotherBackend()
    {
        using var workspace = new TestWorkspace();
        await using var owner = BackendProcess.Start(workspace);
        var sessionId = GetSessionId(await owner.SendAsync("CreateSession"));
        await using var deleter = BackendProcess.Start(workspace);

        var response = await deleter.SendAsync("DeleteSession", sessionId);

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Contains("in use",
            response.GetProperty("error").GetProperty("Message").GetString());
        Assert.True(Directory.Exists(Path.Combine(
            workspace.DataRoot, "sessions", sessionId)));
        Assert.Contains((await deleter.SendAsync("QuerySessions"))
            .GetProperty("result").EnumerateArray(), x =>
                x.GetProperty("SessionId").GetString() == sessionId);
    }

    private static string GetSessionId(JsonElement response)
    {
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetString()!;
    }
}
