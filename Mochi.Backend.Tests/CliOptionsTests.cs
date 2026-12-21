using Mochi.Cli;

namespace Mochi.Backend.Tests;

public sealed class CliOptionsTests
{
    [Fact]
    public void ParsesAgentOptionsAndPrompt()
    {
        var options = CliOptions.Parse(
        [
            "--backend", Path.Combine(Path.GetTempPath(), "Mochi.Backend.exe"),
            "--workdir", Path.GetTempPath(),
            "--session", "abc",
            "--tools", "read, listdir,grep",
            "--thinking", "high",
            "--max-steps", "7",
            "Explain", "this"
        ]);

        Assert.Equal(
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "Mochi.Backend.exe")),
            options.BackendExecutablePath);
        Assert.Equal("abc", options.SessionId);
        Assert.Equal(["read", "listdir", "grep"], options.Tools);
        Assert.Equal("high", options.Thinking);
        Assert.Equal(7, options.MaxSteps);
        Assert.Equal("Explain this", options.Prompt);
    }

    [Fact]
    public void PromptStartingWithADashUsesTheOptionTerminator()
    {
        var options = CliOptions.Parse(["--", "--not-an-option"]);

        Assert.Equal("--not-an-option", options.Prompt);
        Assert.Empty(options.Tools);
        Assert.Equal("low", options.Thinking);
        Assert.Equal(32, options.MaxSteps);
    }

    [Fact]
    public void PromptKeepsWhitespaceInsideASingleArgument()
    {
        var options = CliOptions.Parse(["hello   world"]);

        Assert.Equal("hello   world", options.Prompt);
    }

    [Fact]
    public void RejectsInvalidMaxSteps()
    {
        Assert.Throws<ArgumentException>(
            () => CliOptions.Parse(["--max-steps", "0", "hello"]));
        Assert.Throws<ArgumentException>(
            () => CliOptions.Parse(["--max-steps", "many", "hello"]));
    }
}
