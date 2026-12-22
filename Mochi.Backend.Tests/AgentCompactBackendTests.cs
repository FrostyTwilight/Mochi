using Mochi.Backend.Services;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class AgentCompactBackendTests
{
    [Fact]
    public async Task CompactAgentSummarizesHistoryAndNextFrameStartsFromSummary()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "AddUserText", "earlier question");
        await SendOkAsync(backend, "AddAssistantText", "earlier answer");

        var messageId = (await SendOkAsync(backend, "CompactAgent")).GetInt64();

        Assert.Equal(1, model.RequestCount);
        Assert.Contains("earlier question", model.RequestBodies[0]);
        Assert.Contains("earlier answer", model.RequestBodies[0]);
        using var compactRequest = JsonDocument.Parse(model.RequestBodies[0]);
        var requestMessages = compactRequest.RootElement
            .GetProperty("messages").EnumerateArray().ToArray();
        Assert.Equal(["user", "assistant", "user"],
            requestMessages.Select(message =>
                message.GetProperty("role").GetString()));
        Assert.Contains("Summarize the conversation above",
            requestMessages[^1].GetProperty("content").GetString());
        var compact = Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Compact);
        Assert.Equal(messageId, compact.GetProperty("Id").GetInt64());
        Assert.Equal("Here is a reply.", compact.GetProperty("Content").GetString());

        var completed = (await SendOkAsync(backend, "StepAgent",
                "after compact", "low", "4"))
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.Completed, completed.Outcome);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("Here is a reply.", model.RequestBodies[1]);
        Assert.Contains("after compact", model.RequestBodies[1]);
        Assert.DoesNotContain("earlier question", model.RequestBodies[1]);
        Assert.DoesNotContain("earlier answer", model.RequestBodies[1]);
        using var body = JsonDocument.Parse(model.RequestBodies[1]);
        var messages = body.RootElement.GetProperty("messages")
            .EnumerateArray().ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal("Here is a reply.",
            messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
    }

    [Fact]
    public async Task CompactAgentRestoresSystemPromptsBeforeTheSummary()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "AddSystemText", "first system prompt");
        await SendOkAsync(backend, "AddSystemText", "second system prompt");
        await SendOkAsync(backend, "AddUserText", "earlier question");

        await SendOkAsync(backend, "CompactAgent");
        await SendOkAsync(backend, "AddUserText", "later question");
        await SendOkAsync(backend, "CompactAgent");

        const string expected =
            "first system prompt\n\nsecond system prompt\n\nHere is a reply.";
        var compacts = (await GetMessagesAsync(backend))
            .Where(message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Compact)
            .ToArray();
        Assert.Equal(2, compacts.Length);
        Assert.Equal(expected, compacts[0].GetProperty("Content").GetString());
        Assert.Equal(expected, compacts[1].GetProperty("Content").GetString());

        var completed = (await SendOkAsync(backend, "StepAgent",
                "after compact", "low", "4"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, completed.Outcome);
        using var body = JsonDocument.Parse(model.RequestBodies[^1]);
        var messages = body.RootElement.GetProperty("messages")
            .EnumerateArray().ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Equal(expected, messages[0].GetProperty("content").GetString());
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
    }

    [Fact]
    public async Task CompactAgentClearsSessionInvalidFlag()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        model.FailNextRequestWithInputLimit();
        await SendOkAsync(backend, "UserAsk", "too long");
        await WaitForGlobalEventAsync(backend,
            GlobalEvent.EventKind.ChatFrameFailed, cancellationToken);
        Assert.True(await IsInvalidAsync(backend));

        await SendOkAsync(backend, "CompactAgent");

        Assert.Equal(2, model.RequestCount);
        Assert.False(await IsInvalidAsync(backend));
        Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Compact);
    }

    [Fact]
    public async Task CompactAgentRejectsAnActiveAgentRun()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "SetAgentToolDefaults",
            JsonSerializer.Serialize(new AgentToolDefaults
            {
                Allow = ["echo"]
            }));
        model.ReturnToolCallOnce("call_echo", "echo", """{"text":"hello"}""");
        var continuing = (await SendOkAsync(backend, "StepAgent",
                "use echo", "low", "4"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Continuing, continuing.Outcome);

        var response = await backend.SendAsync("CompactAgent");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            response.GetProperty("error").GetProperty("Type").GetString());
        Assert.Equal(1, model.RequestCount);

        var completed = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, completed.Outcome);
        await SendOkAsync(backend, "CompactAgent");
        Assert.Equal(3, model.RequestCount);
    }

    [Fact]
    public async Task CompactAgentRejectsUnpairedToolcalls()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        model.ReturnToolCallOnce("call_wait", "echo", """{"text":"later"}""");
        var waiting = (await SendOkAsync(backend, "StepAgent",
                "use echo", "low", "4"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.WaitingForTools, waiting.Outcome);
        var messageCount = await GetMessageCountAsync(backend);

        var response = await backend.SendAsync("CompactAgent");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            response.GetProperty("error").GetProperty("Type").GetString());
        Assert.Equal(1, model.RequestCount);
        Assert.Equal(messageCount, await GetMessageCountAsync(backend));
    }

    [Fact]
    public async Task CompactAgentRejectsRunningChatFrame()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.StreamDelay = TimeSpan.FromSeconds(2);
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "UserAsk", "slow question");

        var response = await backend.SendAsync("CompactAgent");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            response.GetProperty("error").GetProperty("Type").GetString());
        await WaitForGlobalEventAsync(backend,
            GlobalEvent.EventKind.ChatFrameFinished, cancellationToken);
        Assert.Equal(1, model.RequestCount);
    }

    private static async Task<JsonElement> SendOkAsync(BackendProcess backend,
        string command, params string[] args)
    {
        var response = await backend.SendAsync(command, args);
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result");
    }

    private static async Task<JsonElement[]> GetMessagesAsync(BackendProcess backend)
    {
        var result = await SendOkAsync(backend, "GetMessages", "0", "100");
        return result.EnumerateArray().Select(value => value.Clone()).ToArray();
    }

    private static async Task<int> GetMessageCountAsync(BackendProcess backend)
    {
        return (await SendOkAsync(backend, "GetMessagesCount")).GetInt32();
    }

    private static async Task<bool> IsInvalidAsync(BackendProcess backend)
    {
        return (await SendOkAsync(backend, "GetMetadata"))
            .GetProperty("IsInvalid").GetBoolean();
    }

    private static async Task WaitForGlobalEventAsync(BackendProcess backend,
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
