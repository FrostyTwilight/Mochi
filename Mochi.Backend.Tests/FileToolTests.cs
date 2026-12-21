using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;

namespace Mochi.Backend.Tests;

public sealed class FileToolTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();
    private ToolContext Context =>
        new("session", _workspace.Root, "custom-state");

    [Fact]
    public void FileReadToolsAreMarkedReadOnly()
    {
        ToolDefinition[] definitions =
        [
            new ReadTool().Definition,
            new ListDirTool().Definition,
            new GrepTool().Definition
        ];

        Assert.All(definitions, definition =>
        {
            Assert.True(definition.Read);
            Assert.False(definition.Write);
            Assert.False(definition.Danger);
            Assert.False(definition.Shell);
        });
    }

    [Fact]
    public async Task ReadReturnsTextAndListDirListsSortedEntries()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("notes.txt", "alpha\r\nβeta\n");
        WriteFile("A.txt", "uppercase");
        WriteFile("sub/inner.txt", "inner");

        var content = await new ReadTool().ExecuteAsync(
            new("notes.txt"), Context, cancellationToken);
        var listing = await new ListDirTool().ExecuteAsync(
            new("."), Context, cancellationToken);
        var subListing = await new ListDirTool().ExecuteAsync(
            new("sub"), Context, cancellationToken);

        Assert.Equal("alpha\r\nβeta\n", content);
        Assert.Equal(
            ["A.txt", "notes.txt", "sub/"],
            listing.Split(Environment.NewLine));
        Assert.Equal("inner.txt", subListing);
    }

    [Fact]
    public async Task GrepSearchesFilesAndSkipsBinaryContent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("src/a.txt", "first\nmatch here\n");
        WriteFile("src/nested/b.cs", "no\nmatch again\n");
        WriteFile("root.txt", "not matching");
        await File.WriteAllBytesAsync(
            Path.Combine(_workspace.Root, "binary.bin"),
            "match\0binary"u8.ToArray(), cancellationToken);
        var grep = new GrepTool();
        var context = Context;

        var results = await grep.ExecuteAsync(
            new(@"(?m)^match\s+\w+$", "src"), context, cancellationToken);
        var singleFile = await grep.ExecuteAsync(
            new("not", "root.txt"), context, cancellationToken);
        var binary = await grep.ExecuteAsync(
            new("match", "binary.bin"), context, cancellationToken);

        Assert.Equal(
            $"src/a.txt:2: match here{Environment.NewLine}" +
            "src/nested/b.cs:2: match again",
            results);
        Assert.Equal("root.txt:1: not matching", singleFile);
        Assert.Equal("", binary);
    }

    [Fact]
    public async Task FileToolsRejectPathsOutsideTheWorkspace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var outside = Path.GetFullPath(
            Path.Combine(_workspace.Root, "..", "outside.txt"));
        var read = new ReadTool();
        var listdir = new ListDirTool();
        var grep = new GrepTool();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => read.ExecuteAsync(new(outside), Context, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => read.ExecuteAsync(
                new(@"..\outside.txt"), Context, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => listdir.ExecuteAsync(new(".."), Context, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => grep.ExecuteAsync(
                new(".", ".."), Context, cancellationToken));
    }

    [Fact]
    public async Task FileToolsRequireAnExistingAbsoluteWorkspace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var read = new ReadTool();
        var listdir = new ListDirTool();
        var grep = new GrepTool();
        var emptyWorkspace = Context with { Workspace = "" };
        var relativeWorkspace = Context with { Workspace = "relative" };
        var missingWorkspace = Context with
        {
            Workspace = Path.Combine(_workspace.Root, "missing")
        };

        foreach (var context in new[] { emptyWorkspace, relativeWorkspace })
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => read.ExecuteAsync(
                    new("file.txt"), context, cancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => listdir.ExecuteAsync(new("."), context, cancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => grep.ExecuteAsync(
                    new(".", "."), context, cancellationToken));
        }
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => read.ExecuteAsync(
                new("file.txt"), missingWorkspace, cancellationToken));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => listdir.ExecuteAsync(
                new("."), missingWorkspace, cancellationToken));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => grep.ExecuteAsync(
                new(".", "."), missingWorkspace, cancellationToken));
    }

    private void WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_workspace.Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
