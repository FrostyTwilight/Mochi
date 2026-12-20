using Mochi.Client;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;
using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class BackendControllerIntegrationTests
{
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
        using var responseReader = new StringReader(responseWriter.ToString());
        var result = await BackendProtocol.ReadResultAsync<BackendStatus>(
            responseReader, cancellationToken);

        Assert.False(result.IsIdle);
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
        Assert.Equal("boom", error.Error.Message);
        Assert.NotNull(error.Error.StackTrace);
    }

    [Fact]
    public async Task FailedCommandReturnsAnErrorAndTheBackendCanRestart()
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

        var status = await controller.RestartAsync(cancellationToken);
        Assert.True(controller.IsRunning);
        Assert.True(status.IsIdle);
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

        var metadata = await controller.SendAsync<SessionMetadata>(
            "GetMetadata", cancellationToken);
        Assert.Equal(sessionId, metadata.SessionId);

        await controller.SendAsync<object?>("Exit", cancellationToken);
        var afterExit = await controller.RestartAsync(cancellationToken);
        Assert.True(controller.IsRunning);
        Assert.True(afterExit.IsIdle);

        await controller.StopAsync(cancellationToken);
        Assert.False(controller.IsRunning);
        var afterStop = await controller.RestartAsync(cancellationToken);
        Assert.True(afterStop.IsIdle);
    }

    [Fact]
    public async Task ControllerCommunicatesOverANamedPipe()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var controller = new BackendController(new BackendControllerOptions
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json"),
            PipeName = "Mochi.Backend.Tests." + Guid.NewGuid().ToString("N")
        });

        var started = await controller.StartAsync(cancellationToken);
        Assert.True(started.IsIdle);

        var sessionId = await controller.SendAsync<string>(
            "CreateSession", cancellationToken);
        var loaded = await controller.GetStatusAsync(cancellationToken);
        Assert.Equal(sessionId, loaded.SessionId);

        await Assert.ThrowsAsync<BackendCommandException>(
            () => controller.SendAsync<bool>("NoSuchCommand", cancellationToken));
        var afterFailure = await controller.RestartAsync(cancellationToken);
        Assert.True(afterFailure.IsIdle);

        await controller.StopAsync(cancellationToken);
        var restarted = await controller.RestartAsync(cancellationToken);
        Assert.True(restarted.IsIdle);
        Assert.True(controller.IsRunning);
    }

    [Fact]
    public async Task ControllerAppliesModelAndBaseUrlSnapshotOnRestart()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var firstModel = await FakeChatCompletionServer.StartAsync("First");
        await using var secondModel = await FakeChatCompletionServer.StartAsync("Second");
        var snapshotPath = Path.Combine(workspace.Root, "backend-snapshot.json");
        await using var controller = new BackendController(new BackendControllerOptions
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = snapshotPath
        });

        var firstStatus = await controller.ApplySnapshotAsync(new MochiConfig
        {
            DataRoot = workspace.DataRoot,
            OpenAIEndpointBaseURL = firstModel.BaseUrl,
            OpenAIKey = "sk-test",
            OpenAIModel = "model-one"
        }, cancellationToken);
        Assert.True(firstStatus.IsIdle);

        await controller.SendAsync<string>("CreateSession", cancellationToken);
        await controller.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);
        await WaitForFrameFinishedAsync(controller, cancellationToken);
        Assert.Equal(1, firstModel.RequestCount);
        Assert.Contains("\"model\":\"model-one\"", firstModel.RequestBodies[0]);

        var secondStatus = await controller.ApplySnapshotAsync(new MochiConfig
        {
            DataRoot = workspace.DataRoot,
            OpenAIEndpointBaseURL = secondModel.BaseUrl,
            OpenAIKey = "sk-test",
            OpenAIModel = "model-two"
        }, cancellationToken);
        Assert.True(secondStatus.IsIdle);

        await controller.SendAsync<string>("CreateSession", cancellationToken);
        await controller.SendAsync<object?>("UserAsk", ["again"], cancellationToken);
        await WaitForFrameFinishedAsync(controller, cancellationToken);
        Assert.Equal(1, firstModel.RequestCount);
        Assert.Equal(1, secondModel.RequestCount);
        Assert.Contains("\"model\":\"model-two\"", secondModel.RequestBodies[0]);
    }

    private static async Task WaitForFrameFinishedAsync(BackendController controller,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var events = await controller.SendAsync<JsonElement>(
                "QueryMessageEvents", ["100"], cancellationToken);
            if (events.EnumerateArray().Any(x =>
                    x.GetProperty("Kind").GetInt32() ==
                        (int)MessageEvent.EventKind.FrameFinished))
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    "The expected backend state was not reached in time.");
            }
            await Task.Delay(25, cancellationToken);
        }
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
}
