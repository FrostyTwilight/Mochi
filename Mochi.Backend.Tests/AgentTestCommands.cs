using Mochi.Protocol.Agents;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

internal static class AgentTestCommands
{
    public static async Task<AgentStepResult> SendStepAsync(BackendProcess backend,
        params string[] args)
    {
        var response = await backend.SendAsync("StepAgent", args);
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        var requestId = response.GetProperty("result").GetString()!;
        var ev = await WaitForRequestEventAsync(backend, requestId,
            GlobalEvent.EventKind.AgentStepFinished,
            GlobalEvent.EventKind.AgentStepFailed);
        if (ev.GetProperty("Kind").GetInt32() ==
            (int)GlobalEvent.EventKind.AgentStepFailed)
        {
            Assert.Fail(
                $"Agent step failed: {ev.GetProperty("Error").GetRawText()}");
        }
        return ev.GetProperty("StepResult").Deserialize<AgentStepResult>()!;
    }

    public static async Task<long> CompactAsync(BackendProcess backend,
        params string[] args)
    {
        var response = await backend.SendAsync("CompactAgent", args);
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        var requestId = response.GetProperty("result").GetString()!;
        var ev = await WaitForRequestEventAsync(backend, requestId,
            GlobalEvent.EventKind.MessageAppended,
            GlobalEvent.EventKind.AgentCompactFailed);
        if (ev.GetProperty("Kind").GetInt32() ==
            (int)GlobalEvent.EventKind.AgentCompactFailed)
        {
            Assert.Fail(
                $"Agent compaction failed: {ev.GetProperty("Error").GetRawText()}");
        }
        return ev.GetProperty("Message").Deserialize<Message>()!.Id;
    }

    public static async Task<JsonElement> WaitForRequestEventAsync(
        BackendProcess backend, string requestId,
        params GlobalEvent.EventKind[] kinds)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var events = await backend.DrainEventsAsync();
            foreach (var ev in events)
            {
                if (!ev.TryGetProperty("RequestId", out var id) ||
                    id.ValueKind != JsonValueKind.String ||
                    id.GetString() != requestId)
                {
                    continue;
                }
                if (!kinds.Contains(
                    (GlobalEvent.EventKind)ev.GetProperty("Kind").GetInt32()))
                {
                    continue;
                }
                return ev;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    $"No matching backend event was observed for request '{requestId}' in time.");
            }
            await Task.Delay(25, cancellationToken);
        }
    }
}
