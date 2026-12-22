using Mochi.Client;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Sessions;
using System.Diagnostics;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class CliIntegrationTests
{
    [Fact]
    public async Task OneShotCliRunsToolThroughAgentLoop()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        model.ReturnToolCallOnce(
            "call_echo", "echo", """{"text":"hello"}""");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath,
            ["--tools", "echo", "use echo"], cancellationToken: cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("Here is a reply.", run.Stdout);
        Assert.Contains("tool echo: Run", run.Stderr);
        Assert.Contains("session:", run.Stderr);
    }

    [Fact]
    public async Task InteractiveCliUsesTheSameSessionForEachPrompt()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            "first\nsecond\n:session\n:quit\n", cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, model.RequestCount);
        Assert.Equal(2, CountOccurrences(run.Stdout, "Here is a reply."));
        Assert.Equal(1, CountOccurrences(run.Stderr, "session:"));
        Assert.DoesNotContain("(none)", run.Stdout);
    }

    [Fact]
    public async Task CliStreamsReasoningToStderr()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        model.StreamingReasoningContent = "thinking about the answer";
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, ["hello"],
            cancellationToken: cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("[thinking] thinking about the answer", run.Stderr);
        Assert.Contains("Here is a reply.", run.Stdout);
    }

    [Fact]
    public async Task InteractiveCliCanDisableAndEnableTools()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        model.ReturnToolCallOnce(
            "call_echo", "echo", """{"text":"hello"}""");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, ["--tools", "echo"],
            "use echo\n:disable echo\nsecond\n:enable echo\nthird\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(4, model.RequestCount);
        Assert.True(RequestHasTool(model.RequestBodies[0], "echo"));
        Assert.True(RequestHasTool(model.RequestBodies[1], "echo"));
        Assert.False(RequestHasTool(model.RequestBodies[2], "echo"));
        Assert.True(RequestHasTool(model.RequestBodies[3], "echo"));
        Assert.Contains("Disabled: echo", run.Stdout);
        Assert.Contains("Enabled: echo", run.Stdout);
        Assert.Contains("tool echo: Run", run.Stderr);
    }

    [Fact]
    public async Task InteractiveCliListsAvailableToolsAndTheirState()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, ["--tools", "echo"],
            ":tools\n:quit\n", cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("echo (enabled):", run.Stdout);
        Assert.Contains("read (disabled):", run.Stdout);
        Assert.Contains("write (disabled):", run.Stdout);
        Assert.Equal(0, model.RequestCount);
    }

    [Fact]
    public async Task InteractiveCliListsAndFiltersSessionsWithoutOpeningThem()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        string firstId;
        string secondId;
        await using (var backend = BackendProcess.Start(workspace, model.BaseUrl))
        {
            firstId = (await backend.SendAsync("CreateSession"))
                .GetProperty("result").GetString()!;
            var metadata = (await backend.SendAsync("GetMetadata"))
                .GetProperty("result").Deserialize<SessionMetadata>()!;
            metadata.SummaryName = "Garden planning";
            metadata.Workspace = @"C:\work\garden";
            await backend.SendAsync("SetMetadata", JsonSerializer.Serialize(metadata));

            secondId = (await backend.SendAsync("CreateSession"))
                .GetProperty("result").GetString()!;
            metadata = (await backend.SendAsync("GetMetadata"))
                .GetProperty("result").Deserialize<SessionMetadata>()!;
            metadata.SummaryName = "Cooking notes";
            metadata.Workspace = @"C:\work\kitchen";
            await backend.SendAsync("SetMetadata", JsonSerializer.Serialize(metadata));
        }

        var run = await RunCliAsync(workspace, snapshotPath,
            ["--session", firstId],
            ":sessions\n:sessions GARDEN\n:sessions missing\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, model.RequestCount);
        Assert.Contains("Garden planning", run.Stdout);
        Assert.Contains(@"C:\work\garden", run.Stdout);
        Assert.Contains("Cooking notes", run.Stdout);
        Assert.Contains("[current]", run.Stdout);
        Assert.Equal(2, CountOccurrences(run.Stdout, firstId));
        Assert.Equal(1, CountOccurrences(run.Stdout, secondId));
        Assert.Contains("No sessions found matching 'missing'.", run.Stdout);
    }

    [Fact]
    public async Task InteractiveCliReportsWhenThereAreNoSessions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            ":sessions\n:session\n:quit\n", cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, model.RequestCount);
        Assert.Contains("No sessions found.", run.Stdout);
        Assert.Contains("(none)", run.Stdout);
        Assert.DoesNotContain("session:", run.Stderr);
    }

    [Fact]
    public async Task InteractiveCliCanAdjustThinkingLevel()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            ":thinking high\nfirst\n:thinking\n:thinking max\nsecond\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("\"reasoning_effort\":\"high\"", model.RequestBodies[0]);
        Assert.Contains("\"reasoning_effort\":\"max\"", model.RequestBodies[1]);
        Assert.Contains("thinking: high", run.Stdout);
        Assert.Contains("thinking: max", run.Stdout);
    }

    [Fact]
    public async Task InteractiveCliInsertsSystemAndAssistantMessages()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            ":system system seed\n:assistant assistant seed\nhello\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(1, model.RequestCount);
        Assert.Contains("Inserted system message", run.Stdout);
        Assert.Contains("Inserted assistant message", run.Stdout);
        Assert.Equal(1, CountOccurrences(run.Stderr, "session:"));

        using var request = JsonDocument.Parse(model.RequestBodies[0]);
        var messages = request.RootElement.GetProperty("messages")
            .EnumerateArray().ToArray();
        Assert.Equal(["system", "assistant", "user"],
            messages.Select(message => message.GetProperty("role").GetString()));
        Assert.Equal("system seed", GetMessageText(messages[0]));
        Assert.Equal("assistant seed", GetMessageText(messages[1]));
        Assert.Equal("hello", GetMessageText(messages[2]));
    }

    [Fact]
    public async Task InteractiveCliInsertsMessagesIntoTheCurrentSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            "first\n:system inserted system\n:assistant inserted assistant\n" +
            "second\n:quit\n", cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, model.RequestCount);
        using var request = JsonDocument.Parse(model.RequestBodies[1]);
        var messages = request.RootElement.GetProperty("messages")
            .EnumerateArray().ToArray();
        Assert.Contains(messages, message =>
            message.GetProperty("role").GetString() == "system" &&
            message.GetProperty("content").GetString() == "inserted system");
        Assert.Contains(messages, message =>
            message.GetProperty("role").GetString() == "assistant" &&
            message.GetRawText().Contains("inserted assistant",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task InteractiveCliRequiresTextForInsertCommands()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            ":system\n:assistant\n:quit\n", cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, model.RequestCount);
        Assert.Contains("Usage: :system <text>", run.Stderr);
        Assert.Contains("Usage: :assistant <text>", run.Stderr);
    }

    [Fact]
    public async Task InteractiveCliCompactsCurrentConversation()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            "first question\n:compact\nsecond question\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(3, model.RequestCount);
        Assert.Contains("Compacted conversation into message", run.Stdout);
        Assert.Contains("first question", model.RequestBodies[1]);
        Assert.DoesNotContain("second question", model.RequestBodies[1]);
        Assert.Contains("Here is a reply.", model.RequestBodies[2]);
        Assert.Contains("second question", model.RequestBodies[2]);
        Assert.DoesNotContain("first question", model.RequestBodies[2]);
    }

    [Fact]
    public async Task InteractiveCliForksAndSwitchesToTheNewSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            "first question\n:fork\nsecond question\n:session\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, model.RequestCount);
        var sourceId = run.Stderr.Split('\n')
            .Single(line => line.StartsWith("session:", StringComparison.Ordinal))
            .Split(' ', StringSplitOptions.TrimEntries)[1];
        var forkedId = run.Stdout.Split('\n')
            .Single(line => line.StartsWith("Forked to session:", StringComparison.Ordinal))
            .Split(':', 2)[1].Trim();
        Assert.NotEqual(sourceId, forkedId);
        Assert.Equal(2, CountOccurrences(run.Stdout, forkedId));
        Assert.Contains("first question", model.RequestBodies[1]);
        Assert.Contains("second question", model.RequestBodies[1]);
    }

    [Fact]
    public async Task InteractiveCliForkCanStopAtAMessageBoundary()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            "first question\n:fork 1\nsecond question\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, model.RequestCount);
        Assert.Contains("Forked to session:", run.Stdout);
        Assert.Contains("first question", model.RequestBodies[1]);
        Assert.Contains("second question", model.RequestBodies[1]);
        Assert.DoesNotContain("Here is a reply.", model.RequestBodies[1]);
    }

    [Fact]
    public async Task InteractiveCliLastSessionCommandsRequireACurrentSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            ":compact\n:fork\n:last-message\n:quit\n", cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, model.RequestCount);
        Assert.Equal(3, CountOccurrences(run.Stdout, "No current session."));
    }

    [Fact]
    public async Task InteractiveCliPrintsTheLastMessageId()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);

        var run = await RunCliAsync(workspace, snapshotPath, [],
            "first question\n:system inserted system\n:last-message\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(1, model.RequestCount);
        var lines = run.Stdout.Split('\n')
            .Select(line => line.Trim())
            .ToArray();
        Assert.Contains("Inserted system message 3.", lines);
        Assert.Contains("3", lines);
    }

    [Fact]
    public async Task InteractiveCliReportsWhenTheCurrentSessionHasNoMessages()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("CLI test");
        var snapshotPath = Path.Combine(workspace.Root, "cli-snapshot.json");
        await WriteSnapshotAsync(workspace, snapshotPath, model.BaseUrl, cancellationToken);
        string sessionId;
        await using (var backend = BackendProcess.Start(workspace, model.BaseUrl))
        {
            sessionId = (await backend.SendAsync("CreateSession"))
                .GetProperty("result").GetString()!;
        }

        var run = await RunCliAsync(workspace, snapshotPath,
            ["--session", sessionId], ":last-message\n:quit\n",
            cancellationToken);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(0, model.RequestCount);
        Assert.Contains("No messages.", run.Stdout);
    }

    private static async Task WriteSnapshotAsync(TestWorkspace workspace,
        string snapshotPath, string baseUrl, CancellationToken cancellationToken)
    {
        await new BackendSnapshotService(snapshotPath).WriteAsync(new BackendConfig
        {
            DataRoot = workspace.DataRoot,
            DeepSeekEndpointBaseURL = baseUrl,
            DeepSeekModel = "deepseek-flash"
        }, cancellationToken);
    }

    private static async Task<CliResult> RunCliAsync(TestWorkspace workspace,
        string snapshotPath, string[] args, string? standardInput = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo(CliExecutablePath)
        {
            WorkingDirectory = workspace.Root,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.Environment[BackendProtocol.ApiKeyEnvironmentVariable] = "sk-test";
        startInfo.ArgumentList.Add("--workdir");
        startInfo.ArgumentList.Add(workspace.Root);
        startInfo.ArgumentList.Add("--snapshot");
        startInfo.ArgumentList.Add(snapshotPath);
        foreach (var arg in args)
        {
            startInfo.ArgumentList.Add(arg);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start Mochi.Cli.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        if (standardInput is not null)
        {
            await process.StandardInput.WriteAsync(standardInput);
        }
        process.StandardInput.Close();

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("Mochi.Cli did not exit in time.");
        }

        return new CliResult(
            process.ExitCode,
            await stdoutTask,
            await stderrTask);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private static bool RequestHasTool(string body, string name)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (!root.TryGetProperty("tools", out var tools) ||
            tools.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        return tools.EnumerateArray().Any(tool =>
            tool.GetProperty("function").GetProperty("name").GetString() == name);
    }

    private static string GetMessageText(JsonElement message)
    {
        var content = message.GetProperty("content");
        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString()!;
        }
        return string.Concat(content.EnumerateArray()
            .Select(part => part.GetProperty("text").GetString()));
    }

    private static string CliExecutablePath
    {
        get
        {
            var testOutput = Path.GetDirectoryName(
                typeof(CliIntegrationTests).Assembly.Location)!;
            var targetFramework = new DirectoryInfo(testOutput).Name;
            var configuration = new DirectoryInfo(testOutput).Parent!.Name;
            var repositoryRoot = Path.GetFullPath(
                Path.Combine(testOutput, "..", "..", "..", ".."));
            return Path.Combine(repositoryRoot, "Mochi.Cli", "bin",
                configuration, targetFramework, "Mochi.Cli.exe");
        }
    }

    private sealed record CliResult(
        int ExitCode, string Stdout, string Stderr);
}
