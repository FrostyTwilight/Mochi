using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Services.Tools.Builtins;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class ShellToolTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private ToolContext CreateContext(
        TestCustomEventEmitter? emitter = null,
        string toolCallId = "call-1")
    {
        return new ToolContext(
            "session", _workspace.Root, "state",
            new PhysicalFileSystem(),
            emitter ?? new TestCustomEventEmitter(),
            toolCallId);
    }

    [Fact]
    public void ShellToolIsMarkedAsAShellCapability()
    {
        var definition = new ShellTool().Definition;

        Assert.Equal("shell", definition.Name);
        Assert.True(definition.Read);
        Assert.True(definition.Write);
        Assert.True(definition.Danger);
        Assert.True(definition.Shell);
    }

    [Fact]
    public async Task ShellRunsPowerShell7InTheSessionWorkspace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        var output = await new ShellTool().ExecuteAsync(
            new("$PSVersionTable.PSVersion.Major; (Get-Location).Path"),
            CreateContext(), cancellationToken);

        var lines = output.Split(Environment.NewLine,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.True(int.Parse(lines[0]) >= 7);
        Assert.Equal(Path.GetFullPath(_workspace.Root), lines[1]);
    }

    [Fact]
    public async Task ShellPublishesStartOutputAndStopEvents()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var events = new TestCustomEventEmitter();

        var output = await new ShellTool().ExecuteAsync(
            new("Write-Output 'hello'"),
            CreateContext(events), cancellationToken);

        var started = Assert.Single(
            events.Events, ev => ev.CustomType == "shell_started");
        Assert.Equal("call-1", started.CustomId);
        using (var payload = JsonDocument.Parse(started.CustomPayload))
        {
            Assert.Equal("Write-Output 'hello'",
                payload.RootElement.GetProperty("command").GetString());
            Assert.True(payload.RootElement.GetProperty("pid").GetInt32() > 0);
        }

        var stdout = events.Events
            .Where(ev => ev.CustomType == "shell_stdout")
            .ToArray();
        Assert.NotEmpty(stdout);
        Assert.All(stdout, ev => Assert.Equal("call-1", ev.CustomId));
        Assert.Equal(output,
            string.Concat(stdout.Select(ev => ev.CustomPayload)));
        Assert.DoesNotContain(
            events.Events, ev => ev.CustomType == "shell_stderr");

        var stopped = events.Events[^1];
        Assert.Equal("shell_stopped", stopped.CustomType);
        Assert.Equal("call-1", stopped.CustomId);
        using var stopPayload = JsonDocument.Parse(stopped.CustomPayload);
        Assert.Equal(0, stopPayload.RootElement
            .GetProperty("exitCode").GetInt32());
        Assert.False(stopPayload.RootElement
            .GetProperty("cancelled").GetBoolean());
    }

    [Fact]
    public async Task ShellWritesStdinAndPublishesStandardError()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var events = new TestCustomEventEmitter();

        var output = await new ShellTool().ExecuteAsync(
            new("[Console]::In.ReadToEnd()", "hello stdin"),
            CreateContext(events), cancellationToken);
        var errorOutput = await new ShellTool().ExecuteAsync(
            new("Write-Output 'hello'; [Console]::Error.WriteLine('warn')"),
            CreateContext(events), cancellationToken);

        Assert.Equal("hello stdin", output.Trim());
        Assert.Contains("hello", errorOutput);
        Assert.Contains("[stderr]", errorOutput);
        Assert.Contains("warn", errorOutput);
        Assert.Contains(events.Events, ev => ev.CustomType == "shell_stderr");
    }

    [Fact]
    public async Task ShellReportsNonZeroExitCodeAsAToolFailure()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var events = new TestCustomEventEmitter();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ShellTool().ExecuteAsync(
                new("Write-Output 'before'; " +
                    "[Console]::Error.WriteLine('oops'); exit 7"),
                CreateContext(events), cancellationToken));

        Assert.Contains("code 7", exception.Message);
        Assert.Contains("before", exception.Message);
        Assert.Contains("oops", exception.Message);
        var stopped = events.Events[^1];
        Assert.Equal("shell_stopped", stopped.CustomType);
        using var payload = JsonDocument.Parse(stopped.CustomPayload);
        Assert.Equal(7, payload.RootElement.GetProperty("exitCode").GetInt32());
        Assert.False(payload.RootElement.GetProperty("cancelled").GetBoolean());
    }

    [Fact]
    public async Task ShellCancellationKillsTheProcessAndPublishesStop()
    {
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(500));
        var events = new TestCustomEventEmitter();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new ShellTool().ExecuteAsync(
                new("Start-Sleep -Seconds 30"),
                CreateContext(events), cancellation.Token)
                .WaitAsync(
                    TimeSpan.FromSeconds(10),
                    TestContext.Current.CancellationToken));

        Assert.Equal("shell_started", events.Events[0].CustomType);
        var stopped = events.Events[^1];
        Assert.Equal("shell_stopped", stopped.CustomType);
        using var payload = JsonDocument.Parse(stopped.CustomPayload);
        Assert.True(payload.RootElement.GetProperty("cancelled").GetBoolean());
    }

    [Fact]
    public async Task ShellRequiresASessionWorkspace()
    {
        var context = new ToolContext(
            "session", "", "state",
            new PhysicalFileSystem(), new TestCustomEventEmitter(), "call-2");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ShellTool().ExecuteAsync(
                new("Get-Location"), context,
                TestContext.Current.CancellationToken));

        Assert.Contains("workspace", exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
