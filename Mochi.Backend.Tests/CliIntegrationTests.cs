using Mochi.Client;
using Mochi.Protocol.Backend;
using System.Diagnostics;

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

    private static async Task WriteSnapshotAsync(TestWorkspace workspace,
        string snapshotPath, string baseUrl, CancellationToken cancellationToken)
    {
        await new BackendSnapshotService(snapshotPath).WriteAsync(new BackendConfig
        {
            DataRoot = workspace.DataRoot,
            OpenAIEndpointBaseURL = baseUrl,
            OpenAIModel = "deepseek-flash"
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
