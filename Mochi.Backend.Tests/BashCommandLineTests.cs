using Mochi.Cli;

namespace Mochi.Backend.Tests;

public sealed class BashCommandLineTests
{
    [Fact]
    public void SplitsArgumentsUsingShellStyleQuotesAndEscapes()
    {
        Assert.Equal(
            ["QuerySessions", "garden notes", "more notes"],
            BashCommandLine.Parse("""QuerySessions "garden notes" 'more notes'"""));

        Assert.Equal(
            ["AddUserText", "foobar bazqux", "", "end"],
            BashCommandLine.Parse("""AddUserText foo"bar baz"'qux' "" end"""));

        Assert.Equal(
            ["AddUserText", "hello \"world\" \\ path"],
            BashCommandLine.Parse("""AddUserText "hello \"world\" \\ path" """));

        Assert.Equal(
            ["AddUserText", @"D:\projects\a b"],
            BashCommandLine.Parse("""AddUserText 'D:\projects\a b'"""));

        Assert.Equal(
            ["AddUserText", "hello world", "#not-comment", @"\", "path"],
            BashCommandLine.Parse("""AddUserText hello\ world \#not-comment \\ path"""));

        Assert.Equal(
            ["QuerySessions", "garden", "notes"],
            BashCommandLine.Parse("QuerySessions\tgarden notes"));
        Assert.Equal(
            ["AddUserText", "hello world"],
            BashCommandLine.Parse("AddUserText hello\\\n\\ world"));
        Assert.Equal(
            ["AddUserText", "hello world"],
            BashCommandLine.Parse("AddUserText \"hello \\\nworld\""));
    }

    [Fact]
    public void HandlesCommentsAndNonExpandingSpecialCharacters()
    {
        Assert.Empty(BashCommandLine.Parse("  # just a comment"));
        Assert.Equal(
            ["QuerySessions", "garden"],
            BashCommandLine.Parse("QuerySessions garden # ignored"));
        Assert.Equal(
            ["AddUserText", "foo#bar", "a # b"],
            BashCommandLine.Parse("""AddUserText foo#bar "a # b" # ignored"""));
        Assert.Equal(
            ["AddUserText", "$HOME `echo x` it's"],
            BashCommandLine.Parse("""AddUserText "$HOME `echo x` it's" """));
    }

    [Fact]
    public void RejectsUnclosedQuotesAndTrailingBackslashes()
    {
        Assert.Throws<FormatException>(
            () => BashCommandLine.Parse("""AddUserText "unclosed"""));
        Assert.Throws<FormatException>(
            () => BashCommandLine.Parse("AddUserText 'unclosed"));
        Assert.Throws<FormatException>(
            () => BashCommandLine.Parse("AddUserText trailing\\"));
    }
}
