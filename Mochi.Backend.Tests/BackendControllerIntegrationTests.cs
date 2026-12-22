using Mochi.Client;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using Mochi.Protocol.Sessions;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class BackendControllerIntegrationTests
{
    static BackendControllerIntegrationTests()
    {
        Environment.SetEnvironmentVariable(
            BackendProtocol.ApiKeyEnvironmentVariable, "sk-test");
    }

    [Fact]
    public async Task ProtocolRoundTripsCommandArgumentsAndResponses()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var args = new[] { "plain", "with space", "line1\nline2", "", "base64:value" };

        using var commandReader = new StringReader(
            BackendProtocol.CreateCommand("Echo", args));
        var command = await BackendProtocol.ReadCommandAsync(
            commandReader, cancellationToken);

        Assert.NotNull(command);
        Assert.Equal("Echo", command.Name);
        Assert.Equal(args, command.Args);

        using var responseWriter = new StringWriter();
        await BackendProtocol.WriteResultAsync(responseWriter,
            new BackendStatus { IsIdle = false, SessionId = "session-id" },
            new JsonSerializerOptions { WriteIndented = true }, cancellationToken);
        using var responseDocument = JsonDocument.Parse(responseWriter.ToString());
        Assert.Equal(BackendMessageTypes.Result,
            responseDocument.RootElement.GetProperty("type").GetString());
        using var responseReader = new StringReader(responseWriter.ToString());
        var result = await BackendProtocol.ReadResultAsync<BackendStatus>(
            responseReader, cancellationToken);

        Assert.False(result.IsIdle);
        Assert.False(result.IsHot);
        Assert.Equal("session-id", result.SessionId);
    }

    [Fact]
    public async Task ProtocolRoundTripsErrorResponses()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var exception = CaptureException();
        using var responseWriter = new StringWriter();
        await BackendProtocol.WriteErrorAsync(responseWriter, exception,
            new JsonSerializerOptions { WriteIndented = true }, cancellationToken);
        using var responseReader = new StringReader(responseWriter.ToString());

        var error = await Assert.ThrowsAsync<BackendCommandException>(
            () => BackendProtocol.ReadResultAsync<int>(
                responseReader, cancellationToken));

        Assert.Equal(typeof(InvalidOperationException).FullName, error.Error.Type);
        Assert.Equal(nameof(InvalidOperationException), error.Error.TypeName);
        Assert.Equal(exception.ToString(), error.Error.Message);
        Assert.NotNull(error.Error.StackTrace);
    }

    [Fact]
    public async Task ProtocolErrorIncludesInnerExceptionAndStackTrace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var exception = CaptureNestedException();
        using var responseWriter = new StringWriter();
        await BackendProtocol.WriteErrorAsync(responseWriter, exception,
            new JsonSerializerOptions { WriteIndented = true }, cancellationToken);
        using var responseReader = new StringReader(responseWriter.ToString());

        var error = await Assert.ThrowsAsync<BackendCommandException>(
            () => BackendProtocol.ReadResultAsync<int>(
                responseReader, cancellationToken));

        Assert.Equal(exception.ToString(), error.Error.Message);
        Assert.Contains("outer boom", error.Error.Message);
        Assert.Contains("inner boom", error.Error.Message);
        Assert.Contains("--->", error.Error.Message);
        Assert.Equal(exception.StackTrace, error.Error.StackTrace);
    }

    [Fact]
    public void ProtocolWritesTypedEventMessages()
    {
        var ev = new GlobalEvent
        {
            Kind = GlobalEvent.EventKind.SessionLoaded,
            SessionId = "session-id"
        };
        using var writer = new StringWriter();
        BackendProtocol.WriteEvent(writer, ev,
            new JsonSerializerOptions { WriteIndented = true });
        using var document = JsonDocument.Parse(writer.ToString());

        Assert.Equal(BackendMessageTypes.Event,
            document.RootElement.GetProperty("type").GetString());
        Assert.Equal("session-id",
            document.RootElement.GetProperty("event").GetProperty("SessionId").GetString());
    }

    [Fact]
    public async Task BackendRequiresApiKeyEnvironmentVariableEvenWhenSnapshotContainsApiKey()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await File.WriteAllTextAsync(
            Path.Combine(workspace.Root, "mochi.backend.conf.json"),
            """{"app":{"data":"./data","api_key":"sk-from-config"}}""", cancellationToken);
        var startInfo = new ProcessStartInfo(BackendProcess.ExecutablePath)
        {
            WorkingDirectory = workspace.Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.Environment.Remove(BackendProtocol.ApiKeyEnvironmentVariable);

        using var process = Process.Start(startInfo)!;
        var stderr = await process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);

        Assert.NotEqual(0, process.ExitCode);
        Assert.Contains(BackendProtocol.ApiKeyEnvironmentVariable, stderr);
    }

    [Fact]
    public async Task FailedCommandReturnsAnErrorAndTheBackendRemainsAvailable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var controller = new BackendController(new BackendControllerOptions
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json")
        });
        await controller.StartAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<BackendCommandException>(
            () => controller.SendAsync<bool>("NoSuchCommand", cancellationToken));
        Assert.Equal(typeof(KeyNotFoundException).FullName, error.Error.Type);
        Assert.True(controller.IsRunning);
        Assert.True((await controller.GetStatusAsync(cancellationToken)).IsIdle);

        await controller.DisposeAsync();
        await using var restarted = CreateController(
            workspace, Path.Combine(workspace.Root, "backend-snapshot.json"));
        var status = await restarted.StartAsync(cancellationToken);
        Assert.True(restarted.IsRunning);
        Assert.True(status.IsIdle);
    }

    [Fact]
    public async Task ControllerCannotBeStartedAgainAfterStopOrDispose()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var controller = CreateController(
            workspace, Path.Combine(workspace.Root, "backend-snapshot.json"));

        await controller.StartAsync(cancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.StartAsync(cancellationToken));

        await controller.StopAsync(cancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => controller.StartAsync(cancellationToken));

        await controller.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => controller.StartAsync(cancellationToken));
    }

    [Fact]
    public async Task SessionScopedCommandFailsWhileIdleWithoutCreatingSessionFiles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var controller = CreateController(
            workspace, Path.Combine(workspace.Root, "backend-snapshot.json"));
        await controller.StartAsync(cancellationToken);

        var error = await Assert.ThrowsAsync<BackendCommandException>(
            () => controller.SendAsync<long>("AddUserText", ["hello"], cancellationToken));
        Assert.Contains("session must be open", error.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(workspace.Root, "messages.db")));
        Assert.False(File.Exists(Path.Combine(workspace.Root, "metadata.json")));
    }

    [Fact]
    public async Task ControllerStartsSendsCommandsAndRestartsAfterExit()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var snapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json");
        await using var controller = new BackendController(new BackendControllerOptions
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = snapshotPath
        });

        var started = await controller.StartAsync(cancellationToken);
        Assert.True(controller.IsRunning);
        Assert.True(started.IsIdle);
        Assert.Equal("", started.SessionId);
        Assert.True(File.Exists(snapshotPath));

        var sessionId = await controller.SendAsync<string>(
            "CreateSession", cancellationToken);
        var loaded = await controller.GetStatusAsync(cancellationToken);
        Assert.False(loaded.IsIdle);
        Assert.Equal(sessionId, loaded.SessionId);

        var commands = await controller.SendAsync<string[]>(
            "GetCommands", cancellationToken);
        Assert.Contains("GetCommands", commands);
        Assert.Contains("GetBackendStatus", commands);
        Assert.Contains("SetMetadata", commands);
        Assert.Contains("QueueRunFrame", commands);
        Assert.DoesNotContain("RunFrame", commands);
        Assert.Contains("TemporaryChat", commands);
        Assert.Contains("RunToolcall", commands);
        Assert.Contains("DenyToolcall", commands);
        Assert.Contains("CancelToolcalls", commands);
        Assert.Contains("AddToolcallResultMessage", commands);
        Assert.Contains("GetPendingToolcalls", commands);
        Assert.Contains("GetFrameStatus", commands);
        Assert.Contains("StepAgent", commands);
        Assert.Contains("PauseAgent", commands);
        Assert.Contains("StopAgent", commands);
        Assert.Contains("CompactAgent", commands);
        Assert.Contains("AgentCompact", commands);
        Assert.Contains("SetAgentToolDefaults", commands);
        Assert.Contains("GetAgentToolDefaults", commands);
        Assert.Contains("EnableTool", commands);
        Assert.Contains("DisableTool", commands);
        Assert.Contains("GetTools", commands);
        Assert.Contains("AddCompactText", commands);
        Assert.Contains("AddSystemText", commands);
        Assert.Contains("AddAssistantText", commands);
        Assert.DoesNotContain("SetHumanOutput", commands);
        Assert.DoesNotContain("QueryGlobalEvents", commands);
        Assert.DoesNotContain("ClearGlobalEvents", commands);

        var metadata = await controller.SendAsync<SessionMetadata>(
            "GetMetadata", cancellationToken);
        Assert.Equal(sessionId, metadata.SessionId);

        await controller.SendAsync<object?>("Exit", cancellationToken);
        await controller.DisposeAsync();

        await using var afterExitController = CreateController(workspace, snapshotPath);
        var afterExit = await afterExitController.StartAsync(cancellationToken);
        Assert.True(afterExitController.IsRunning);
        Assert.True(afterExit.IsIdle);

        await afterExitController.StopAsync(cancellationToken);
        Assert.False(afterExitController.IsRunning);
        await afterExitController.DisposeAsync();

        await using var afterStopController = CreateController(workspace, snapshotPath);
        var afterStop = await afterStopController.StartAsync(cancellationToken);
        Assert.True(afterStop.IsIdle);
    }

    [Fact]
    public async Task ControllerCommunicatesOverANamedPipe()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var snapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json");
        var pipeName = "Mochi.Backend.Tests." + Guid.NewGuid().ToString("N");
        await using var controller = CreateController(workspace, snapshotPath, pipeName);

        var started = await controller.StartAsync(cancellationToken);
        Assert.True(started.IsIdle);

        var sessionId = await controller.SendAsync<string>(
            "CreateSession", cancellationToken);
        var loaded = await controller.GetStatusAsync(cancellationToken);
        Assert.Equal(sessionId, loaded.SessionId);

        await Assert.ThrowsAsync<BackendCommandException>(
            () => controller.SendAsync<bool>("NoSuchCommand", cancellationToken));

        await controller.DisposeAsync();
        await using var afterFailureController = CreateController(
            workspace, snapshotPath, pipeName);
        var afterFailure = await afterFailureController.StartAsync(cancellationToken);
        Assert.True(afterFailure.IsIdle);

        await afterFailureController.StopAsync(cancellationToken);
        await afterFailureController.DisposeAsync();

        await using var restarted = CreateController(workspace, snapshotPath, pipeName);
        var restartedStatus = await restarted.StartAsync(cancellationToken);
        Assert.True(restartedStatus.IsIdle);
        Assert.True(restarted.IsRunning);
    }

    [Fact]
    public async Task ControllerAppliesModelAndBaseUrlSnapshotOnRestart()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var firstModel = await FakeChatCompletionServer.StartAsync("First");
        await using var secondModel = await FakeChatCompletionServer.StartAsync("Second");
        var snapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json");
        await using var controller = CreateController(workspace, snapshotPath);

        var snapshotService = new BackendSnapshotService(snapshotPath);
        await snapshotService.WriteAsync(new BackendConfig
        {
            DataRoot = workspace.DataRoot,
            OpenAIEndpointBaseURL = firstModel.BaseUrl,
            OpenAIModel = "model-one"
        }, cancellationToken);
        var firstStatus = await controller.StartAsync(cancellationToken);
        Assert.True(firstStatus.IsIdle);

        await controller.SendAsync<string>("CreateSession", cancellationToken);
        await controller.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);
        await WaitForFrameFinishedAsync(controller, cancellationToken);
        Assert.Equal(1, firstModel.RequestCount);
        Assert.Equal("Bearer sk-test", firstModel.AuthorizationHeaders[0]);
        Assert.Contains("\"model\":\"model-one\"", firstModel.RequestBodies[0]);

        await controller.DisposeAsync();
        await snapshotService.WriteAsync(new BackendConfig
        {
            DataRoot = workspace.DataRoot,
            OpenAIEndpointBaseURL = secondModel.BaseUrl,
            OpenAIModel = "model-two"
        }, cancellationToken);
        await using var secondController = CreateController(workspace, snapshotPath);
        var secondStatus = await secondController.StartAsync(cancellationToken);
        Assert.True(secondStatus.IsIdle);

        await secondController.SendAsync<string>("CreateSession", cancellationToken);
        await secondController.SendAsync<object?>("UserAsk", ["again"], cancellationToken);
        await WaitForFrameFinishedAsync(secondController, cancellationToken);
        Assert.Equal(1, firstModel.RequestCount);
        Assert.Equal(1, secondModel.RequestCount);
        Assert.Contains("\"model\":\"model-two\"", secondModel.RequestBodies[0]);
    }

    [Fact]
    public async Task ControllerReceivesPushedEvents()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var controller = CreateController(
            workspace, Path.Combine(workspace.Root, "backend-snapshot.json"));
        await controller.StartAsync(cancellationToken);

        var sessionId = await controller.SendAsync<string>(
            "CreateSession", cancellationToken);
        var loaded = await WaitForEventAsync(controller,
            GlobalEvent.EventKind.SessionLoaded, cancellationToken);
        Assert.Equal(sessionId, loaded.SessionId);
    }

    [Fact]
    public async Task ControllerPassesExplicitApiKeyToBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        var snapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json");
        await new BackendSnapshotService(snapshotPath).WriteAsync(
            new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                OpenAIEndpointBaseURL = model.BaseUrl
            }, cancellationToken);
        await using var controller = CreateController(
            workspace, snapshotPath, apiKey: "sk-explicit");
        await controller.StartAsync(cancellationToken);

        await controller.SendAsync<string>("CreateSession", cancellationToken);
        await controller.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);
        await WaitForFrameFinishedAsync(controller, cancellationToken);

        Assert.Equal("Bearer sk-explicit", model.AuthorizationHeaders[0]);
    }

    [Fact]
    public async Task FrameEndPushesFinalMessageAndGeneratedTitleMetadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync(
            "Generated title");
        var snapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json");
        await new BackendSnapshotService(snapshotPath).WriteAsync(
            new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                OpenAIEndpointBaseURL = model.BaseUrl
            }, cancellationToken);
        await using var controller = CreateController(workspace, snapshotPath);
        await controller.StartAsync(cancellationToken);
        var sessionId = await controller.SendAsync<string>(
            "CreateSession", cancellationToken);
        await controller.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);

        GlobalEvent? finalMessage = null;
        GlobalEvent? titleMetadata = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            var ev = await controller.GlobalEvents.ReadAsync(timeout.Token);
            if (ev.Kind == GlobalEvent.EventKind.MessageUpdated &&
                ev.Message is { Kind: Message.MessageKind.Assistant, IsBroken: false })
            {
                finalMessage = ev;
            }
            else if (ev.Kind == GlobalEvent.EventKind.MetadataChanged &&
                ev.Metadata is { SummaryName: "Generated title" })
            {
                titleMetadata = ev;
            }
            else if (ev.Kind == GlobalEvent.EventKind.ChatFrameFinished)
            {
                break;
            }
        }

        Assert.NotNull(finalMessage);
        Assert.Equal("stop", finalMessage.Message!.FinishReason);
        Assert.NotNull(titleMetadata);
        Assert.Equal(sessionId, titleMetadata.SessionId);
        Assert.Equal(sessionId, titleMetadata.Metadata!.SessionId);

        var metadata = await controller.SendAsync<SessionMetadata>(
            "GetMetadata", cancellationToken);
        metadata.SummaryName = "Renamed";
        await controller.SendAsync<SessionMetadata>(
            "SetMetadata", [JsonSerializer.Serialize(metadata)], cancellationToken);
        var renamed = await WaitForEventAsync(controller, ev =>
            ev.Kind == GlobalEvent.EventKind.MetadataChanged &&
            ev.Metadata is { SummaryName: "Renamed" }, cancellationToken);
        Assert.Equal(sessionId, renamed.SessionId);
    }

    [Fact]
    public async Task RunToolcallReturnsImmediatelyAndLaterCommandsAreServed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.ReturnToolCallOnce("call_wait", "fixture_wait", "{}");
        var snapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json");
        var assemblyPath =
            typeof(Mochi.Backend.Tests.FixtureTools.WaitTool).Assembly.Location;
        await new BackendSnapshotService(snapshotPath).WriteAsync(
            new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                OpenAIEndpointBaseURL = model.BaseUrl,
                Tools =
                [
                    new ToolConfig
                    {
                        Assembly = assemblyPath,
                        Sha = Convert.ToHexString(SHA256.HashData(
                            await File.ReadAllBytesAsync(
                                assemblyPath, cancellationToken))),
                        State = "2000"
                    }
                ]
            }, cancellationToken);
        await using var controller = CreateController(workspace, snapshotPath);
        await controller.StartAsync(cancellationToken);
        await controller.SendAsync<string>("CreateSession", cancellationToken);
        await controller.SendAsync<string[]>(
            "EnableTool", ["fixture_wait"], cancellationToken);
        await controller.SendAsync<object?>(
            "UserAsk", ["go"], cancellationToken);
        await WaitForFrameFinishedAsync(controller, cancellationToken);
        var messages = await controller.SendAsync<Message[]>(
            "GetMessages", ["0", "100"], cancellationToken);
        var toolcall = Assert.Single(messages, message =>
            message.Kind == Message.MessageKind.Toolcall);
        var requestIds = await controller.SendAsync<string[]>("RunToolcall",
            [toolcall.ToolCallId!], cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
        var requestId = Assert.Single(requestIds);
        Assert.True(Guid.TryParseExact(requestId, "N", out _));
        var started = await WaitForEventAsync(controller,
            ev => ev.Kind == GlobalEvent.EventKind.Custom &&
                ev.CustomType == "fixture_wait_started",
            cancellationToken);
        Assert.Equal("fixture_wait_started", started.CustomType);
        Assert.True(controller.IsRunning);

        var status = await controller.GetStatusAsync(cancellationToken);
        Assert.False(status.IsIdle);
        var completed = await WaitForEventAsync(controller,
            ev => ev.Kind == GlobalEvent.EventKind.MessageAppended &&
                ev.Message is { Kind: Message.MessageKind.ToolcallResult } &&
                ev.Message.ToolCallId == toolcall.ToolCallId,
            cancellationToken);
        Assert.Equal("done", completed.Message!.Content);
        Assert.Equal(requestId, completed.RequestId);
    }

    [Fact]
    public async Task CancelingCommandBeforeDispatchStopsBackend()
    {
        using var workspace = new TestWorkspace();
        using var cancelSource = new CancellationTokenSource();
        await using var controller = CreateController(
            workspace, Path.Combine(workspace.Root, "backend-snapshot.json"));
        await controller.StartAsync(TestContext.Current.CancellationToken);
        cancelSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => controller.SendAsync<object?>(
                "GetBackendStatus", cancelSource.Token));

        Assert.False(controller.IsRunning);
    }

    private static async Task WaitForFrameFinishedAsync(BackendController controller,
        CancellationToken cancellationToken)
    {
        await WaitForEventAsync(controller,
            GlobalEvent.EventKind.ChatFrameFinished, cancellationToken);
    }

    private static async Task<GlobalEvent> WaitForEventAsync(
        BackendController controller, GlobalEvent.EventKind kind,
        CancellationToken cancellationToken)
    {
        return await WaitForEventAsync(
            controller, ev => ev.Kind == kind, cancellationToken);
    }

    private static async Task<GlobalEvent> WaitForEventAsync(
        BackendController controller, Func<GlobalEvent, bool> predicate,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            while (true)
            {
                var ev = await controller.GlobalEvents.ReadAsync(timeout.Token);
                if (predicate(ev))
                {
                    return ev;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "The expected backend event was not received in time.");
        }
    }

    private static BackendController CreateController(TestWorkspace workspace,
        string snapshotPath, string? pipeName = null, string? apiKey = null)
    {
        return new BackendController(new BackendControllerOptions
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = snapshotPath,
            PipeName = pipeName,
            ApiKey = apiKey
        });
    }

    private static Exception CaptureException()
    {
        try
        {
            throw new InvalidOperationException("boom");
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static Exception CaptureNestedException()
    {
        try
        {
            try
            {
                throw new ArgumentException("inner boom");
            }
            catch (Exception inner)
            {
                throw new InvalidOperationException("outer boom", inner);
            }
        }
        catch (Exception exception)
        {
            return exception;
        }
    }
}
