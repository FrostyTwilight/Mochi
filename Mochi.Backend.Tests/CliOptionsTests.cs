using Mochi.Cli;

namespace Mochi.Backend.Tests;

public sealed class CliOptionsTests
{
    [Fact]
    public void OneShotShellArgumentsArePreservedExactly()
    {
        var options = CliOptions.Parse(
        [
            "--backend", Path.Combine(Path.GetTempPath(), "Mochi.Backend.exe"),
            "--workdir", Path.GetTempPath(),
            "AddUserText", "hello   world", "", "it's"
        ]);

        Assert.Equal(
            ["AddUserText", "hello   world", "", "it's"],
            BashCommandLine.Parse(options.CommandLine!));
    }

    [Fact]
    public void ASingleQuotedCommandLineIsParsedByTheShellParser()
    {
        var options = CliOptions.Parse(
        [
            "--backend", Path.Combine(Path.GetTempPath(), "Mochi.Backend.exe"),
            "--workdir", Path.GetTempPath(),
            "QuerySessions 'garden notes'"
        ]);

        Assert.Equal(
            ["QuerySessions", "garden notes"],
            BashCommandLine.Parse(options.CommandLine!));
    }
}
