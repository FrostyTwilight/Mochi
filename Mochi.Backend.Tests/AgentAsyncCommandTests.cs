using Mochi.Protocol.Agents;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class AgentAsyncCommandTests
{
    [Fact]
    public async Task StepAgentReturnsBeforeTheModelFrameFinishes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.StreamingGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");

        var response = await backend.SendAsync("StepAgent", "hello", "low", "4")
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        var requestId = response.GetProperty("result").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(requestId));
        await WaitForAsync(() => model.RequestCount >= 1, cancellationToken);
        var earlyEvents = await backend.DrainEventsAsync();
        Assert.DoesNotContain(earlyEvents, ev =>
            ev.GetProperty("Kind").GetInt32() ==
                (int)GlobalEvent.EventKind.AgentStepFinished);

        model.StreamingGate.SetResult();
        var finished = await AgentTestCommands.WaitForRequestEventAsync(
            backend, requestId, GlobalEvent.EventKind.AgentStepFinished);
        var result = finished.GetProperty("StepResult")
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.Step);
        Assert.Equal("Here is a reply.", result.Text);
        Assert.Equal("stop", result.FinishReason);
    }

    [Fact]
    public async Task StepAgentRejectsAnOverlappingRequest()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.StreamingGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");

        var first = await SendOkAsync(backend, "StepAgent", "hello", "low", "4");
        var requestId = first.GetString()!;
        await WaitForAsync(() => model.RequestCount >= 1, cancellationToken);

        var overlapping = await backend.SendAsync("StepAgent", "again", "low", "4");

        Assert.Equal(0, overlapping.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            overlapping.GetProperty("error").GetProperty("Type").GetString());
        model.StreamingGate.SetResult();
        var finished = await AgentTestCommands.WaitForRequestEventAsync(
            backend, requestId, GlobalEvent.EventKind.AgentStepFinished);
        Assert.Equal(AgentStepOutcome.Completed,
            finished.GetProperty("StepResult")
                .Deserialize<AgentStepResult>()!.Outcome);
    }

    [Fact]
    public async Task StepAgentPublishesAFailedResultWhenTheModelFails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        model.FailNextRequest();

        var requestId = (await SendOkAsync(backend, "StepAgent",
            "hello", "low", "4")).GetString()!;
        var finished = await AgentTestCommands.WaitForRequestEventAsync(
            backend, requestId, GlobalEvent.EventKind.AgentStepFinished);
        var result = finished.GetProperty("StepResult")
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.Failed, result.Outcome);
        Assert.NotNull(result.Error);
        Assert.Equal(1, result.Step);
    }

    [Fact]
    public async Task CompactAgentReturnsBeforeTheModelFinishesAndRejectsOtherConversationWork()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.NonStreamingGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "AddUserText", "earlier question");

        var response = await backend.SendAsync("CompactAgent")
            .WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        var requestId = response.GetProperty("result").GetString()!;
        Assert.False(string.IsNullOrWhiteSpace(requestId));
        await WaitForAsync(() => model.RequestCount >= 1, cancellationToken);

        var step = await backend.SendAsync("StepAgent", "hello", "low", "4");
        Assert.Equal(0, step.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            step.GetProperty("error").GetProperty("Type").GetString());
        var frame = await backend.SendAsync("QueueRunFrame");
        Assert.Equal(0, frame.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            frame.GetProperty("error").GetProperty("Type").GetString());
        var secondCompact = await backend.SendAsync("CompactAgent");
        Assert.Equal(0, secondCompact.GetProperty("ok").GetInt32());
        Assert.Equal(1, model.RequestCount);

        model.NonStreamingGate.SetResult();
        var appended = await AgentTestCommands.WaitForRequestEventAsync(
            backend, requestId, GlobalEvent.EventKind.MessageAppended);
        var compact = appended.GetProperty("Message").Deserialize<Message>()!;

        Assert.Equal(Message.MessageKind.Compact, compact.Kind);
        Assert.True(compact.Id > 0);
        Assert.Equal("Here is a reply.", compact.Content);
    }

    [Fact]
    public async Task CompactAgentPublishesAFailureEventWhenTheModelFails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "AddUserText", "earlier question");
        model.FailNextRequest();

        var requestId = (await SendOkAsync(backend, "CompactAgent")).GetString()!;
        var failed = await AgentTestCommands.WaitForRequestEventAsync(
            backend, requestId, GlobalEvent.EventKind.AgentCompactFailed);

        Assert.Equal(requestId, failed.GetProperty("RequestId").GetString());
        Assert.True(failed.TryGetProperty("Error", out var error));
        Assert.Equal(JsonValueKind.Object, error.ValueKind);
        Assert.Equal(1, model.RequestCount);
    }

    private static async Task<JsonElement> SendOkAsync(BackendProcess backend,
        string command, params string[] args)
    {
        var response = await backend.SendAsync(command, args);
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result");
    }

    private static async Task WaitForAsync(Func<bool> predicate,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (!predicate())
        {
            await Task.Delay(25, timeout.Token);
        }
    }
}
