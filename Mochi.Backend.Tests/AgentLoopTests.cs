using Microsoft.Extensions.DependencyInjection;
using Mochi.Client.Agents;
using Mochi.Client.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class AgentLoopTests
{
    static AgentLoopTests()
    {
        Environment.SetEnvironmentVariable(
            BackendProtocol.ApiKeyEnvironmentVariable, "sk-test");
    }

    [Fact]
    public async Task SimpleRunCompletesAndAnExistingSessionCanRunAgain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "hello",
            Profile = new AgentProfile(),
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(1, result.Steps);
        Assert.Equal("Here is a reply.", result.Text);
        Assert.Equal("stop", result.FinishReason);
        Assert.False(string.IsNullOrEmpty(result.SessionId));
        Assert.Equal(1, factory.Created);
        Assert.All(observer.Events,
            ev => Assert.Equal(result.RunId, ev.RunId));
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.RunCompleted);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.BackendEvent &&
                ev.BackendEvent?.Kind == GlobalEvent.EventKind.MessageChunkAppended);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.BackendEvent &&
                ev.BackendEvent?.Kind == GlobalEvent.EventKind.ChatFrameFinished);

        var second = await runner.RunAsync(new AgentRunRequest
        {
            SessionId = result.SessionId,
            Prompt = "again",
            Profile = new AgentProfile()
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, second.Outcome);
        Assert.Equal(1, second.Steps);
        Assert.Equal(2, model.RequestCount);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task RequestBackendProfileSelectsTheSessionBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var defaultModel =
            await FakeChatCompletionServer.StartAsync("Default");
        await using var selectedModel =
            await FakeChatCompletionServer.StartAsync("Selected");
        var defaultProfile = CreateProfile(workspace, defaultModel.BaseUrl);
        var selectedProfile = new BackendProfile
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = Path.Combine(workspace.Root, "selected-snapshot.json"),
            Config = new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                DeepSeekEndpointBaseURL = selectedModel.BaseUrl,
                DeepSeekModel = "selected-model"
            }
        };
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(defaultProfile, factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "hello",
            Profile = new AgentProfile(),
            BackendProfile = selectedProfile
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(0, defaultModel.RequestCount);
        Assert.Equal(1, selectedModel.RequestCount);
        Assert.Contains("\"model\":\"selected-model\"",
            selectedModel.RequestBodies[0]);
        Assert.Equal(1, factory.Created);

        var next = await runner.RunAsync(new AgentRunRequest
        {
            SessionId = result.SessionId,
            Prompt = "again",
            Profile = new AgentProfile(),
            BackendProfile = selectedProfile
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, next.Outcome);
        Assert.Equal(2, selectedModel.RequestCount);
        Assert.Equal(0, defaultModel.RequestCount);
        Assert.Equal(1, factory.Created);

        var restarted = await runner.RunAsync(new AgentRunRequest
        {
            SessionId = result.SessionId,
            Prompt = "switch profile",
            Profile = new AgentProfile(),
            BackendProfile = defaultProfile
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, restarted.Outcome);
        Assert.Equal(1, defaultModel.RequestCount);
        Assert.Equal(2, selectedModel.RequestCount);
        Assert.Equal(2, factory.Created);

        var driver = await runtime.OpenSessionAsync(
            result.SessionId, cancellationToken);
        await Assert.ThrowsAsync<ArgumentException>(
            () => runner.RunAsync(new AgentRunRequest
            {
                Prompt = "driver",
                Profile = new AgentProfile(),
                BackendProfile = selectedProfile
            }, driver, cancellationToken));
        await driver.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentRunsOnTheSameSessionWaitForTheCurrentRun()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();

        var warmup = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "warmup",
            Profile = new AgentProfile()
        }, cancellationToken: cancellationToken);
        model.StreamDelay = TimeSpan.FromSeconds(1);
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = new RecordingObserver
        {
            OnEvent = ev =>
            {
                if (ev.Kind == AgentEventKind.BackendEvent &&
                    ev.BackendEvent?.Kind ==
                    GlobalEvent.EventKind.MessageChunkAppended)
                {
                    started.TrySetResult();
                }
            }
        };

        var first = runner.RunAsync(new AgentRunRequest
        {
            SessionId = warmup.SessionId,
            Prompt = "first",
            Profile = new AgentProfile(),
            Observer = observer
        }, cancellationToken: cancellationToken);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        var second = runner.RunAsync(new AgentRunRequest
        {
            SessionId = warmup.SessionId,
            Prompt = "second",
            Profile = new AgentProfile()
        }, cancellationToken: cancellationToken);
        await Task.Delay(100, cancellationToken);

        Assert.False(second.IsCompleted);
        var firstResult = await first;
        var secondResult = await second;
        Assert.Equal(AgentRunOutcome.Completed, firstResult.Outcome);
        Assert.Equal(AgentRunOutcome.Completed, secondResult.Outcome);
        Assert.Equal(3, model.RequestCount);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task AllowedToolRunsAndItsResultContinuesTheLoop()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce(
            "call_echo", "echo", """{"text":"hello"}""");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "use echo",
            Profile = new AgentProfile { AllowedTools = ["echo"] },
            ToolPolicy = RunAllowedToolsPolicy.Instance,
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.Steps);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallDecided &&
                ev.Decision?.Kind == ToolDecisionKind.Run);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallCompleted &&
                ev.ToolResult?.Content == "hello");
        Assert.Contains("hello", model.RequestBodies[1]);
    }

    [Fact]
    public async Task ToolPolicyReturnsBackendAllowAndDenyLists()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce(
            "call_echo", "echo", """{"text":"policy allowed"}""");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var observer = new RecordingObserver();
        var policy = new StaticDefaultsPolicy(new AgentToolDefaults
        {
            Allow = ["echo"]
        });

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "use echo",
            Profile = new AgentProfile(),
            ToolPolicy = policy,
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(2, model.RequestCount);
        Assert.Equal(0, policy.DecisionCalls);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallCompleted &&
                ev.ToolResult?.Content == "policy allowed");
    }

    [Fact]
    public async Task DisallowedToolIsDeniedWithoutAskingThePolicy()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce("call_echo", "echo");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var policy = new RecordingPolicy(_ => ToolDecision.Run);
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "use echo",
            Profile = new AgentProfile(),
            ToolPolicy = policy,
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.Steps);
        Assert.Empty(policy.Calls);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallDecided &&
                ev.Decision?.Kind == ToolDecisionKind.Deny);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallCompleted &&
                ev.ToolResult?.Content ==
                "Tool call was denied by the frontend.");
    }

    [Fact]
    public async Task ApprovalToolsRemainEnabledAndAreDecidedByThePolicy()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce(
            "call_echo", "echo", """{"text":"approved"}""");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var policy = new RecordingPolicy(
            _ => ToolDecision.Run, approvalTools: ["echo"]);
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "run it",
            Profile = new AgentProfile(),
            ToolPolicy = policy,
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        var call = Assert.Single(policy.Calls);
        Assert.Equal("echo", call.Name);
        Assert.Contains("approved", call.Arguments);
        using (var request = JsonDocument.Parse(model.RequestBodies[0]))
        {
            Assert.Contains(
                request.RootElement.GetProperty("tools").EnumerateArray(),
                tool => tool.GetProperty("function").GetProperty("name")
                    .GetString() == "echo");
        }
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallCompleted &&
                ev.ToolResult?.Content == "approved");
    }

    [Fact]
    public async Task UnhandledToolCallsAreDeniedWithoutAPolicy()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce("call_missing", "missing");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "use echo",
            Profile = new AgentProfile { AllowedTools = ["echo"] },
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallDecided &&
                ev.Decision?.Kind == ToolDecisionKind.Deny);
    }

    [Fact]
    public async Task ExternalToolResultIsAppendedAndContinuesTheLoop()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce("call_custom", "custom_tool");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var policy = new RecordingPolicy(
            _ => ToolDecision.ExternalResult("external result"));
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "use echo",
            Profile = new AgentProfile { AllowedTools = ["echo"] },
            ToolPolicy = policy,
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.Steps);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallCompleted &&
                ev.ToolResult?.Content == "external result");
        Assert.Contains("external result", model.RequestBodies[1]);
    }

    [Fact]
    public async Task MaxStepsCancelsPendingToolCallsAndAllowsAnotherRun()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce("call_echo", "echo");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var policy = new RecordingPolicy(_ => ToolDecision.Run);
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "use echo",
            Profile = new AgentProfile
            {
                AllowedTools = ["echo"],
                MaxSteps = 1
            },
            ToolPolicy = policy,
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.MaxStepsReached, result.Outcome);
        Assert.Equal(1, result.Steps);
        Assert.Equal(1, model.RequestCount);
        Assert.Empty(policy.Calls);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.ToolCallCancelled &&
                ev.ToolResult?.Content ==
                "Tool call was cancelled by the frontend.");

        var next = await runner.RunAsync(new AgentRunRequest
        {
            SessionId = result.SessionId,
            Prompt = "continue",
            Profile = new AgentProfile()
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, next.Outcome);
        Assert.Equal(1, next.Steps);
        Assert.Equal(2, model.RequestCount);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task CancellationHardStopsBackendAndNextRunStartsANewOne()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.StreamDelay = TimeSpan.FromSeconds(5);
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        using var runCancellation = new CancellationTokenSource();
        var observer = new RecordingObserver
        {
            OnEvent = ev =>
            {
                if (ev.Kind == AgentEventKind.BackendEvent &&
                    ev.BackendEvent?.Kind ==
                    GlobalEvent.EventKind.MessageChunkAppended)
                {
                    runCancellation.Cancel();
                }
            }
        };

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "hello",
            Profile = new AgentProfile(),
            Observer = observer
        }, cancellationToken: runCancellation.Token);

        Assert.Equal(AgentRunOutcome.Cancelled, result.Outcome);
        Assert.Equal(1, result.Steps);
        Assert.Equal(1, factory.Created);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.RunCancelled);

        await using var reopened = await runtime.OpenSessionAsync(
            result.SessionId, cancellationToken);
        Assert.Equal(2, factory.Created);
        var status = await reopened.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.Equal(result.SessionId, status.SessionId);
        Assert.False(status.IsHot);
    }

    [Fact]
    public async Task CancellingDuringToolDecisionLeavesPendingCallsForTheNextRun()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce("call_missing", "missing");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        using var runCancellation = new CancellationTokenSource();
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "use echo",
            Profile = new AgentProfile { AllowedTools = ["echo"] },
            ToolPolicy = new CancellingPolicy(runCancellation),
            Observer = observer
        }, cancellationToken: runCancellation.Token);

        Assert.Equal(AgentRunOutcome.Cancelled, result.Outcome);
        Assert.Equal(1, result.Steps);
        Assert.Equal(1, factory.Created);

        var next = await runner.RunAsync(new AgentRunRequest
        {
            SessionId = result.SessionId,
            Prompt = "continue",
            Profile = new AgentProfile()
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, next.Outcome);
        Assert.Equal(1, next.Steps);
        Assert.Equal(2, factory.Created);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task FrameFailureReturnsFailedAndAnotherRunCanRetryTheSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.FailNextRequest();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var observer = new RecordingObserver();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "hello",
            Profile = new AgentProfile(),
            Observer = observer
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Failed, result.Outcome);
        Assert.Equal(1, result.Steps);
        Assert.NotNull(result.Error);
        Assert.Contains(observer.Events,
            ev => ev.Kind == AgentEventKind.RunFailed);
        Assert.Equal(1, factory.Created);

        var retry = await runner.RunAsync(new AgentRunRequest
        {
            SessionId = result.SessionId,
            Prompt = "retry",
            Profile = new AgentProfile()
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, retry.Outcome);
        Assert.Equal(1, retry.Steps);
        Assert.Equal(2, model.RequestCount);
        Assert.Equal(1, factory.Created);
    }

    [Fact]
    public async Task HotDriverCanBeReusedForSequentialRunsOnTheSameSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);

        var first = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "first",
            Profile = new AgentProfile()
        }, driver, cancellationToken);
        var second = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "second",
            Profile = new AgentProfile()
        }, driver, cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, first.Outcome);
        Assert.Equal(AgentRunOutcome.Completed, second.Outcome);
        Assert.Equal(2, model.RequestCount);
        Assert.Equal(1, factory.Created);
        Assert.Equal(driver.SessionId, first.SessionId);
        Assert.Equal(driver.SessionId, second.SessionId);
        var status = await driver.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.True(status.IsHot);
        Assert.Equal(driver.SessionId, status.SessionId);
        await driver.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentRunsOnTheSameDriverAreRejected()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.StreamDelay = TimeSpan.FromSeconds(5);
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);
        using var runCancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = new RecordingObserver
        {
            OnEvent = ev =>
            {
                if (ev.Kind == AgentEventKind.BackendEvent &&
                    ev.BackendEvent?.Kind ==
                    GlobalEvent.EventKind.MessageChunkAppended)
                {
                    started.TrySetResult();
                }
            }
        };

        var running = runner.RunAsync(new AgentRunRequest
        {
            Prompt = "first",
            Profile = new AgentProfile(),
            Observer = observer
        }, driver, runCancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runner.RunAsync(new AgentRunRequest
            {
                Prompt = "second",
                Profile = new AgentProfile()
            }, driver, cancellationToken));

        runCancellation.Cancel();
        var result = await running;
        Assert.Equal(AgentRunOutcome.Cancelled, result.Outcome);
        await driver.DisposeAsync();
    }

    [Fact]
    public async Task BackendIdleCleanupDoesNotStopAnActiveAgentRun()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.StreamDelay = TimeSpan.FromSeconds(5);
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory, options =>
            {
                options.BackendInactivityTimeout = TimeSpan.FromSeconds(1);
                options.BackendCleanupInterval = TimeSpan.FromMilliseconds(30);
            });
        var runner = provider.GetRequiredService<IAgentRunner>();
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);
        using var runCancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var observer = new RecordingObserver
        {
            OnEvent = ev =>
            {
                if (ev.Kind == AgentEventKind.BackendEvent &&
                    ev.BackendEvent?.Kind ==
                    GlobalEvent.EventKind.MessageChunkAppended)
                {
                    started.TrySetResult();
                }
            }
        };

        var running = runner.RunAsync(new AgentRunRequest
        {
            Prompt = "first",
            Profile = new AgentProfile(),
            Observer = observer
        }, driver, runCancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
        await Task.Delay(TimeSpan.FromMilliseconds(1400), cancellationToken);

        Assert.False(running.IsCompleted);
        runCancellation.Cancel();
        var result = await running;
        Assert.Equal(AgentRunOutcome.Cancelled, result.Outcome);
        await driver.DisposeAsync();
    }

    [Fact]
    public async Task ChunkHandlerReceivesStreamingChunks()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var chunks = new List<AgentChunk>();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "hello",
            Profile = new AgentProfile(),
            OnChunk = (chunk, _) =>
            {
                chunks.Add(chunk);
                return ValueTask.CompletedTask;
            }
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        var chunk = Assert.Single(chunks);
        Assert.Equal(result.RunId, chunk.RunId);
        Assert.Equal(result.SessionId, chunk.SessionId);
        Assert.Equal(1, chunk.Step);
        Assert.Equal("Here is a reply.", chunk.Content);
        Assert.Null(chunk.ReasoningContent);
        Assert.Null(chunk.ToolCallArguments);
        Assert.True(chunk.ParentMessageId > 0);
        Assert.True(chunk.Id > 0);
    }

    [Fact]
    public async Task CustomEventHandlerReceivesToolEventsBeforeToolCompletion()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Agent test");
        model.ReturnToolCallOnce("call_wait", "fixture_wait", "{}");
        var assemblyPath =
            typeof(Mochi.Backend.Tests.FixtureTools.WaitTool).Assembly.Location;
        var profile = new BackendProfile
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = Path.Combine(workspace.Root, "wait-snapshot.json"),
            Config = new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                DeepSeekEndpointBaseURL = model.BaseUrl,
                DeepSeekModel = "deepseek-flash",
                Tools =
                [
                    new ToolConfig
                    {
                        Assembly = assemblyPath,
                        State = "10"
                    }
                ]
            }
        };
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(profile, factory);
        var runner = provider.GetRequiredService<IAgentRunner>();
        var observer = new RecordingObserver();
        var customEvents = new List<AgentCustomEvent>();

        var result = await runner.RunAsync(new AgentRunRequest
        {
            Prompt = "wait",
            Profile = new AgentProfile { AllowedTools = ["fixture_wait"] },
            ToolPolicy = RunAllowedToolsPolicy.Instance,
            Observer = observer,
            OnCustomEvent = (customEvent, _) =>
            {
                customEvents.Add(customEvent);
                return ValueTask.CompletedTask;
            }
        }, cancellationToken: cancellationToken);

        Assert.Equal(AgentRunOutcome.Completed, result.Outcome);
        Assert.Equal(2, result.Steps);
        var customEvent = Assert.Single(customEvents);
        Assert.Equal(result.RunId, customEvent.RunId);
        Assert.Equal(result.SessionId, customEvent.SessionId);
        Assert.Equal(1, customEvent.Step);
        Assert.Equal("fixture_wait_started", customEvent.CustomType);
        Assert.Equal(result.SessionId, customEvent.CustomId);
        Assert.Equal("10", customEvent.CustomPayload);

        var customIndex = observer.Events.FindIndex(ev =>
            ev.Kind == AgentEventKind.BackendEvent &&
            ev.BackendEvent?.Kind == GlobalEvent.EventKind.Custom);
        var completedIndex = observer.Events.FindIndex(ev =>
            ev.Kind == AgentEventKind.ToolCallCompleted);
        Assert.True(customIndex >= 0);
        Assert.True(completedIndex > customIndex);
        Assert.Contains(observer.Events, ev =>
            ev.Kind == AgentEventKind.BackendEvent &&
            ev.BackendEvent?.Kind == GlobalEvent.EventKind.Custom);
    }

    private static BackendProfile CreateProfile(TestWorkspace workspace,
        string baseUrl)
    {
        return new BackendProfile
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = Path.Combine(workspace.Root, "agent-snapshot.json"),
            Config = new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                DeepSeekEndpointBaseURL = baseUrl,
                DeepSeekModel = "deepseek-flash"
            }
        };
    }

    private static ServiceProvider CreateProvider(BackendProfile profile,
        CountingBackendFactory factory,
        Action<SessionRuntimeOptions>? configureRuntime = null)
    {
        var services = new ServiceCollection();
        services.AddMochiClientSessions(options =>
        {
            options.DefaultProfile = profile;
            configureRuntime?.Invoke(options);
        });
        services.AddMochiClientAgents();
        services.AddSingleton<IBackendFactory>(factory);
        return services.BuildServiceProvider();
    }

    private sealed class RecordingPolicy(
        Func<AgentToolCall, ToolDecision> decide,
        IReadOnlyList<string>? approvalTools = null) : IToolPolicy
    {
        public List<AgentToolCall> Calls { get; } = [];

        public IReadOnlyList<string> GetApprovalTools(AgentProfile profile,
            IReadOnlyList<string> availableTools)
        {
            return approvalTools ?? [];
        }

        public ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
            AgentToolCallContext context, CancellationToken cancellationToken)
        {
            Calls.Add(toolCall);
            return ValueTask.FromResult(decide(toolCall));
        }
    }

    private sealed class CancellingPolicy(CancellationTokenSource source)
        : IToolPolicy
    {
        public async ValueTask<ToolDecision> DecideAsync(
            AgentToolCall toolCall, AgentToolCallContext context,
            CancellationToken cancellationToken)
        {
            source.Cancel();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return ToolDecision.Run;
        }
    }

    private sealed class StaticDefaultsPolicy(AgentToolDefaults defaults)
        : IToolPolicy
    {
        public int DecisionCalls { get; private set; }

        public AgentToolDefaults GetToolDefaults(AgentProfile profile,
            IReadOnlyList<string> availableTools)
        {
            return defaults;
        }

        public ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
            AgentToolCallContext context, CancellationToken cancellationToken)
        {
            DecisionCalls++;
            return ValueTask.FromResult(ToolDecision.Deny);
        }
    }

    private sealed class RecordingObserver : IAgentObserver
    {
        public List<AgentEvent> Events { get; } = [];
        public Action<AgentEvent>? OnEvent { get; init; }

        public ValueTask OnEventAsync(AgentEvent agentEvent)
        {
            Events.Add(agentEvent);
            OnEvent?.Invoke(agentEvent);
            return ValueTask.CompletedTask;
        }
    }
}
