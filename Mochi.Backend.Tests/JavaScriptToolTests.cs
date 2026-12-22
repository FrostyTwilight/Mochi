using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Services.Tools.Builtins;

namespace Mochi.Backend.Tests;

public sealed class JavaScriptToolTests
{
    private static ToolContext CreateContext()
    {
        return new ToolContext(
            "session", Path.GetTempPath(), "state",
            new PhysicalFileSystem(), new TestCustomEventEmitter());
    }

    [Fact]
    public void JavaScriptToolIsNotMarkedAsAFileOrShellCapability()
    {
        var definition = new JavaScriptTool().Definition;

        Assert.Equal("js", definition.Name);
        Assert.False(definition.Read);
        Assert.False(definition.Write);
        Assert.False(definition.Danger);
        Assert.False(definition.Shell);
    }

    [Fact]
    public async Task JavaScriptRunsAndCapturesConsoleOutput()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tool = new JavaScriptTool();

        var output = await tool.ExecuteAsync(
            new("""
                const values = [1, 2, 3];
                console.log("sum", values.reduce((a, b) => a + b, 0));
                console.log({ answer: 42 });
                values.length
                """),
            CreateContext(), cancellationToken);

        Assert.Equal(
            ["sum 6", """{"answer":42}""", "3"],
            output.Split(Environment.NewLine));
    }

    [Fact]
    public async Task JavaScriptHasNoHostOrModuleApis()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var output = await new JavaScriptTool().ExecuteAsync(
            new("""
                JSON.stringify([
                  typeof process,
                  typeof require,
                  typeof module,
                  typeof fetch,
                  typeof System,
                  typeof console.log
                ])
                """),
            CreateContext(), cancellationToken);

        Assert.Equal(
            """["undefined","undefined","undefined","undefined","undefined","function"]""",
            output);
    }

    [Fact]
    public async Task JavaScriptStateDoesNotLeakBetweenExecutions()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var tool = new JavaScriptTool();

        await tool.ExecuteAsync(
            new("globalThis.leaked = 123;"), CreateContext(), cancellationToken);
        var output = await tool.ExecuteAsync(
            new("typeof leaked"), CreateContext(), cancellationToken);

        Assert.Equal("undefined", output);
    }

    [Fact]
    public async Task JavaScriptStopsAnInfiniteLoop()
    {
        await Assert.ThrowsAnyAsync<Exception>(
            () => new JavaScriptTool().ExecuteAsync(
                    new("while (true) {}"), CreateContext(),
                    TestContext.Current.CancellationToken)
                .WaitAsync(
                    TimeSpan.FromSeconds(10),
                    TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task JavaScriptHonorsCancellation()
    {
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new JavaScriptTool().ExecuteAsync(
                    new("while (true) {}"), CreateContext(), cancellation.Token)
                .WaitAsync(
                    TimeSpan.FromSeconds(10),
                    TestContext.Current.CancellationToken));
    }
}
