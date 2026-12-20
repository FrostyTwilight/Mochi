using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class SessionLockIntegrationTests
{
    [Fact]
    public async Task ConflictingOpenExitsTheSecondBackendAndKeepsTheOwnerAlive()
    {
        using var workspace = new TestWorkspace();
        await using var first = BackendProcess.Start(workspace);
        await using var second = BackendProcess.Start(workspace);
        var firstSession = GetSessionId(await first.SendAsync("CreateSession"));

        var failure = await second.SendAsync("OpenSession", firstSession);
        Assert.Equal(0, failure.GetProperty("ok").GetInt32());
        var error = failure.GetProperty("error");
        Assert.EndsWith("IOException", error.GetProperty("Type").GetString());
        Assert.NotEmpty(error.GetProperty("Message").GetString()!);
        await second.StopAsync();

        Assert.Equal(firstSession, GetSessionId(await first.SendAsync("GetSessionId")));

        // Switching sessions releases the session the backend held before.
        _ = GetSessionId(await first.SendAsync("CreateSession"));
        await using var third = BackendProcess.Start(workspace);
        Assert.Equal(firstSession, GetSessionId(await third.SendAsync("OpenSession", firstSession)));
    }

    [Fact]
    public async Task SwitchingClosingAndCrashingReleaseTheSession()
    {
        using var workspace = new TestWorkspace();
        await using var first = BackendProcess.Start(workspace);
        await using var second = BackendProcess.Start(workspace);

        var firstSession = GetSessionId(await first.SendAsync("CreateSession"));
        var secondSession = GetSessionId(await second.SendAsync("CreateSession"));
        Assert.NotEqual(firstSession, secondSession);

        var thirdSession = GetSessionId(await first.SendAsync("CreateSession"));
        Assert.Equal(firstSession, GetSessionId(await second.SendAsync("OpenSession", firstSession)));
        Assert.Equal(secondSession, GetSessionId(await first.SendAsync("OpenSession", secondSession)));

        // Killing the owner without running cleanup still releases its OS lock.
        await second.StopAsync(kill: true);
        Assert.Equal(firstSession, GetSessionId(await first.SendAsync("OpenSession", firstSession)));

        // A normal stdin-EOF shutdown releases the last session as well.
        await first.StopAsync();
        await using var third = BackendProcess.Start(workspace);
        Assert.Equal(firstSession, GetSessionId(await third.SendAsync("OpenSession", firstSession)));

        Assert.NotEqual(thirdSession, firstSession);
    }

    [Fact]
    public async Task ConcurrentOpenAttemptsHaveExactlyOneWinner()
    {
        using var workspace = new TestWorkspace();

        const int rounds = 8;
        for (var i = 0; i < rounds; i++)
        {
            await using var first = BackendProcess.Start(workspace);
            await using var second = BackendProcess.Start(workspace);
            var sessionId = Guid.NewGuid().ToString("N");
            var results = await Task.WhenAll(
                TryOpenAsync(first, sessionId),
                TryOpenAsync(second, sessionId));

            Assert.Equal(1, results.Count(result => result.Ok));

            await first.StopAsync();
            await second.StopAsync();
        }
    }

    private static async Task<(bool Ok, JsonElement Response)> TryOpenAsync(
        BackendProcess backend, string sessionId)
    {
        try
        {
            var response = await backend.SendAsync("OpenSession", sessionId);
            return (response.GetProperty("ok").GetInt32() == 1, response);
        }
        catch (InvalidOperationException)
        {
            // The backend that loses the lock exits with a fatal error.
            return (false, default);
        }
    }

    private static string GetSessionId(JsonElement response)
    {
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetString()
            ?? throw new InvalidOperationException("The backend returned no session id.");
    }
}
