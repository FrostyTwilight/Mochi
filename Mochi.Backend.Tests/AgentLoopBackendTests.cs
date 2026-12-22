using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class AgentLoopBackendTests
{
    [Fact]
    public async Task StepAgentRunsAllowListedToolAndAdvancesToCompletion()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        var defaults = await SendOkAsync(backend, "SetAgentToolDefaults",
            JsonSerializer.Serialize(new AgentToolDefaults
            {
                Allow = ["echo"]
            }));
        Assert.Equal(["echo"], defaults.GetProperty("Allow")
            .EnumerateArray().Select(value => value.GetString()));
        model.ReturnToolCallOnce("call_echo", "echo", """{"text":"hello"}""");

        var first = (await SendOkAsync(backend, "StepAgent",
                "use echo", "low", "4"))
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.Continuing, first.Outcome);
        Assert.Equal(1, first.Step);
        var action = Assert.Single(first.ToolActions);
        Assert.Equal(AgentToolActionKind.Run, action.Kind);
        Assert.Equal("echo", action.ToolName);
        Assert.Equal("hello", action.Result!.Content);
        Assert.Empty(first.PendingToolCalls);

        var second = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, second.Outcome);
        Assert.Equal(2, second.Step);
        Assert.Equal("Here is a reply.", second.Text);
        Assert.Equal("stop", second.FinishReason);
        Assert.Equal(2, model.RequestCount);
        var result = Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.ToolcallResult);
        Assert.Equal("hello", result.GetProperty("Content").GetString());
    }

    [Fact]
    public async Task StepAgentDeniesDenyListedToolAndContinues()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "SetAgentToolDefaults",
            JsonSerializer.Serialize(new AgentToolDefaults
            {
                Deny = ["echo"]
            }));
        model.ReturnToolCallOnce("call_denied");

        var first = (await SendOkAsync(backend, "StepAgent",
                "use echo", "low", "4"))
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.Continuing, first.Outcome);
        var action = Assert.Single(first.ToolActions);
        Assert.Equal(AgentToolActionKind.Deny, action.Kind);
        Assert.Equal(ToolcallService.DeniedResult, action.Result!.Content);
        var second = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, second.Outcome);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task UnlistedToolWaitsForAClientDecisionBeforeTheNextStep()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        model.ReturnToolCallOnce("call_wait", "echo", """{"text":"later"}""");

        var first = (await SendOkAsync(backend, "StepAgent",
                "use echo", "low", "4"))
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.WaitingForTools, first.Outcome);
        Assert.Equal(1, first.Step);
        Assert.Empty(first.ToolActions);
        var pending = Assert.Single(first.PendingToolCalls);
        Assert.Equal("echo", pending.ToolCallFuncName);
        Assert.Equal(1, model.RequestCount);

        await SendOkAsync(backend, "SetAgentToolDefaults",
            JsonSerializer.Serialize(new AgentToolDefaults
            {
                Allow = ["echo"]
            }));
        var second = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, second.Outcome);
        Assert.Equal(2, second.Step);
        var action = Assert.Single(second.ToolActions);
        Assert.Equal(AgentToolActionKind.Run, action.Kind);
        Assert.Equal("later", action.Result!.Content);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task StepAgentHandlesEveryAutoToolEvenWhenAnUnlistedToolComesFirst()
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
        model.ReturnToolCallsOnce(
            ("call_unlisted", "missing", "{}"),
            ("call_echo", "echo", """{"text":"automatic"}"""));

        var first = (await SendOkAsync(backend, "StepAgent",
                "use tools", "low", "4"))
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.WaitingForTools, first.Outcome);
        var action = Assert.Single(first.ToolActions);
        Assert.Equal(AgentToolActionKind.Run, action.Kind);
        Assert.Equal("automatic", action.Result!.Content);
        var pending = Assert.Single(first.PendingToolCalls);
        Assert.Equal("missing", pending.ToolCallFuncName);

        await SendOkAsync(backend, "DenyToolcall", pending.ToolCallId!);
        var second = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, second.Outcome);
        Assert.Equal(2, second.Step);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task PauseAgentStopsBetweenFramesSoUserTextCanBeAdded()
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

        var first = (await SendOkAsync(backend, "StepAgent",
                "use echo", "low", "4"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Continuing, first.Outcome);
        Assert.True((await SendOkAsync(backend, "PauseAgent")).GetBoolean());
        await SendOkAsync(backend, "AddUserText", "new direction");

        var paused = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Paused, paused.Outcome);
        Assert.Equal(1, paused.Step);
        Assert.Equal(1, model.RequestCount);

        var resumed = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, resumed.Outcome);
        Assert.Equal(2, resumed.Step);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("new direction", model.RequestBodies[1]);
    }

    [Fact]
    public async Task PauseAgentWaitsUntilUnresolvedToolsAreHandled()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        model.ReturnToolCallOnce("call_wait", "echo", """{"text":"resolved"}""");

        var waiting = (await SendOkAsync(backend, "StepAgent",
                "use echo", "low", "4"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.WaitingForTools, waiting.Outcome);
        Assert.True((await SendOkAsync(backend, "PauseAgent")).GetBoolean());
        var stillWaiting = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.WaitingForTools, stillWaiting.Outcome);
        Assert.Equal(1, model.RequestCount);

        await SendOkAsync(backend, "SetAgentToolDefaults",
            JsonSerializer.Serialize(new AgentToolDefaults
            {
                Allow = ["echo"]
            }));
        var paused = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Paused, paused.Outcome);
        Assert.Equal(1, paused.Step);
        var action = Assert.Single(paused.ToolActions);
        Assert.Equal(AgentToolActionKind.Run, action.Kind);
        Assert.Equal("resolved", action.Result!.Content);
        Assert.Equal(1, model.RequestCount);

        await SendOkAsync(backend, "AddUserText", "after tools");
        var resumed = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, resumed.Outcome);
        Assert.Equal(2, resumed.Step);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("after tools", model.RequestBodies[1]);
    }

    [Fact]
    public async Task UserInterjectDuringPendingToolWaitsUntilToolResultInHistory()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        model.ReturnToolCallOnce("call_wait", "echo", """{"text":"tool result"}""");

        var waiting = (await SendOkAsync(backend, "StepAgent",
                "start", "low", "4"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.WaitingForTools, waiting.Outcome);
        var pending = Assert.Single(waiting.PendingToolCalls);
        await SendOkAsync(backend, "UserInterject", "please hurry");
        await SendOkAsync(backend, "DenyToolcall", pending.ToolCallId!);

        var completed = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, completed.Outcome);
        Assert.Equal(2, model.RequestCount);
        using var body = JsonDocument.Parse(model.RequestBodies[1]);
        Assert.Equal(["user", "assistant", "tool", "user"],
            body.RootElement.GetProperty("messages").EnumerateArray()
                .Select(message => message.GetProperty("role").GetString()));
        Assert.Contains("please hurry", model.RequestBodies[1]);
    }

    [Fact]
    public async Task AgentToolListCommandsReplaceTheirLists()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var backend = BackendProcess.Start(workspace);
        await SendOkAsync(backend, "CreateSession");

        var empty = await SendOkAsync(backend, "GetAgentToolDefaults");
        Assert.Empty(empty.GetProperty("Allow").EnumerateArray());
        Assert.Empty(empty.GetProperty("Deny").EnumerateArray());

        await SendOkAsync(backend, "SetAgentAllowedTools", "echo");
        await SendOkAsync(backend, "SetAgentDeniedTools", "write");
        var defaults = (await SendOkAsync(backend, "GetAgentToolDefaults"))
            .Deserialize<AgentToolDefaults>()!;
        Assert.Equal(["echo"], defaults.Allow);
        Assert.Equal(["write"], defaults.Deny);
    }

    [Fact]
    public void GlobalEventServiceBroadcastsToInProcessSubscribers()
    {
        var output = new TestEventOutput();
        var events = new GlobalEventService(output.Output);
        var firstReceived = new List<GlobalEvent>();
        var secondReceived = new List<GlobalEvent>();
        var subscription = events.Subscribe(firstReceived.Add);
        using var secondSubscription = events.Subscribe(secondReceived.Add);
        var custom = new GlobalEvent
        {
            Kind = GlobalEvent.EventKind.Custom,
            SessionId = "session"
        };

        events.Publish(custom);

        Assert.Same(custom, Assert.Single(firstReceived));
        Assert.Same(custom, Assert.Single(secondReceived));
        Assert.True(output.TryDequeue(out var outputEvent));
        Assert.Equal(custom.Kind, outputEvent.Kind);

        subscription.Dispose();
        events.Publish(new GlobalEvent
        {
            Kind = GlobalEvent.EventKind.Custom,
            SessionId = "session"
        });
        Assert.Single(firstReceived);
        Assert.Equal(2, secondReceived.Count);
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
}
