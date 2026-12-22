using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Services.Tools.Builtins;
using Mochi.Protocol.Backend;
using System.Text;

namespace Mochi.Backend.Tests;

public sealed class FileToolTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();
    private ToolContext Context =>
        new("session", _workspace.Root, "custom-state",
            new PhysicalFileSystem(), new TestCustomEventEmitter());

    [Fact]
    public async Task FileToolsUseTheFilesystemFromToolContext()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var fileSystem = new FakeFileSystem();
        var context = new ToolContext(
            "session", FakeFileSystem.Root, "state", fileSystem,
            new TestCustomEventEmitter());
        var read = new ReadTool();
        var listdir = new ListDirTool();
        var grep = new GrepTool();
        var edit = new EditTool();
        var write = new WriteTool();

        var content = await read.ExecuteAsync(
            new("notes.txt"), context, cancellationToken);
        var listing = await listdir.ExecuteAsync(
            new("."), context, cancellationToken);
        var matches = await grep.ExecuteAsync(
            new("hello", "."), context, cancellationToken);
        var editResult = await edit.ExecuteAsync(
            new("notes.txt", "world", "there"), context, cancellationToken);
        var updated = await read.ExecuteAsync(
            new("notes.txt"), context, cancellationToken);
        var writeResult = await write.ExecuteAsync(
            new("created.txt", "new content"), context, cancellationToken);
        var created = await read.ExecuteAsync(
            new("created.txt"), context, cancellationToken);

        Assert.Equal("hello\nworld\n", content);
        Assert.Equal($"notes.txt{Environment.NewLine}sub/", listing);
        Assert.Equal("notes.txt:1: hello", matches);
        Assert.Equal("Edited 'notes.txt'.", editResult);
        Assert.Equal("hello\nthere\n", updated);
        Assert.Equal("Wrote 'created.txt'.", writeResult);
        Assert.Equal("new content", created);
    }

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
    public void EditToolIsMarkedReadWrite()
    {
        var definition = new EditTool().Definition;

        Assert.True(definition.Read);
        Assert.True(definition.Write);
        Assert.False(definition.Danger);
        Assert.False(definition.Shell);
    }

    [Fact]
    public void WriteToolIsMarkedWritable()
    {
        var definition = new WriteTool().Definition;

        Assert.False(definition.Read);
        Assert.True(definition.Write);
        Assert.False(definition.Danger);
        Assert.False(definition.Shell);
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
    public async Task EditReplacesOneExactTextMatch()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("notes.txt", "alpha\r\nβeta\r\nalpha\r\n");

        var result = await new EditTool().ExecuteAsync(
            new("notes.txt", "βeta", "gamma\r\ndelta"),
            Context, cancellationToken);

        Assert.Equal("Edited 'notes.txt'.", result);
        Assert.Equal(
            "alpha\r\ngamma\r\ndelta\r\nalpha\r\n",
            File.ReadAllText(Path.Combine(_workspace.Root, "notes.txt")));
    }

    [Fact]
    public async Task EditCanDeleteTextWithAnEmptyReplacement()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("notes.txt", "one two");

        await new EditTool().ExecuteAsync(
            new("notes.txt", "two", ""), Context, cancellationToken);

        Assert.Equal("one ", File.ReadAllText(
            Path.Combine(_workspace.Root, "notes.txt")));
    }

    [Fact]
    public async Task EditFailsWithoutChangingTheFile()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("notes.txt", "one two one");
        var edit = new EditTool();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => edit.ExecuteAsync(
                new("notes.txt", "one", "1"), Context, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => edit.ExecuteAsync(
                new("notes.txt", "three", "3"), Context, cancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(
            () => edit.ExecuteAsync(
                new("notes.txt", "", "x"), Context, cancellationToken));
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => edit.ExecuteAsync(
                new("missing.txt", "one", "1"), Context, cancellationToken));
        Assert.Equal("one two one", File.ReadAllText(
            Path.Combine(_workspace.Root, "notes.txt")));
    }

    [Fact]
    public async Task WriteCreatesAndOverwritesTextFiles()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("notes.txt", "old");
        var write = new WriteTool();

        var created = await write.ExecuteAsync(
            new("created.txt", "hello\r\nβeta"), Context, cancellationToken);
        await write.ExecuteAsync(
            new("notes.txt", "replaced"), Context, cancellationToken);

        Assert.Equal("Wrote 'created.txt'.", created);
        Assert.Equal("hello\r\nβeta", File.ReadAllText(
            Path.Combine(_workspace.Root, "created.txt")));
        Assert.Equal("replaced", File.ReadAllText(
            Path.Combine(_workspace.Root, "notes.txt")));
    }

    [Fact]
    public async Task WriteRequiresAnExistingParentDirectory()
    {
        var cancellationToken = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => new WriteTool().ExecuteAsync(
                new("missing/file.txt", "content"), Context, cancellationToken));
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
        var edit = new EditTool();
        var write = new WriteTool();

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
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => edit.ExecuteAsync(
                new(outside, "a", "b"), Context, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => edit.ExecuteAsync(
                new(@"..\outside.txt", "a", "b"), Context, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => write.ExecuteAsync(
                new(outside, "content"), Context, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => write.ExecuteAsync(
                new(@"..\outside.txt", "content"), Context, cancellationToken));
    }

    [Fact]
    public async Task FileToolsRequireAnExistingAbsoluteWorkspace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var read = new ReadTool();
        var listdir = new ListDirTool();
        var grep = new GrepTool();
        var edit = new EditTool();
        var write = new WriteTool();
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
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => edit.ExecuteAsync(
                    new("file.txt", "a", "b"), context, cancellationToken));
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => write.ExecuteAsync(
                    new("file.txt", "content"), context, cancellationToken));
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
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => edit.ExecuteAsync(
                new("file.txt", "a", "b"), missingWorkspace, cancellationToken));
        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => write.ExecuteAsync(
                new("file.txt", "content"), missingWorkspace, cancellationToken));
    }

    [Fact]
    public void DangerFileToolsAreMarkedDangerous()
    {
        var read = new ReadDangerTool().Definition;
        var write = new WriteDangerTool().Definition;
        var edit = new EditDangerTool().Definition;
        var listdir = new ListDirDangerTool().Definition;
        var grep = new GrepDangerTool().Definition;

        Assert.Equal(
            ["read_danger", "write_danger", "edit_danger",
                "listdir_danger", "grep_danger"],
            new[] { read, write, edit, listdir, grep }
                .Select(definition => definition.Name));
        Assert.All([read, write, edit, listdir, grep], definition =>
        {
            Assert.True(definition.Danger);
            Assert.False(definition.Shell);
        });
        Assert.True(read.Read);
        Assert.False(read.Write);
        Assert.False(write.Read);
        Assert.True(write.Write);
        Assert.True(edit.Read);
        Assert.True(edit.Write);
        Assert.True(listdir.Read);
        Assert.False(listdir.Write);
        Assert.True(grep.Read);
        Assert.False(grep.Write);
    }

    [Fact]
    public async Task DangerFileToolsReadAndWriteOutsideTheWorkspace()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var outside = new TestWorkspace();
        var outsideFile = Path.Combine(outside.Root, "outside.txt");
        File.WriteAllText(outsideFile, "outside hello\nneedle\n");
        var nestedDirectory = Path.Combine(outside.Root, "nested");
        Directory.CreateDirectory(nestedDirectory);
        var nestedFile = Path.Combine(nestedDirectory, "child.txt");
        File.WriteAllText(nestedFile, "needle nested\n");

        var context = Context;
        var read = new ReadDangerTool();
        var write = new WriteDangerTool();
        var edit = new EditDangerTool();
        var listdir = new ListDirDangerTool();
        var grep = new GrepDangerTool();

        Assert.Equal("outside hello\nneedle\n",
            await read.ExecuteAsync(new(outsideFile), context, cancellationToken));
        Assert.Equal(
            $"nested/{Environment.NewLine}outside.txt",
            await listdir.ExecuteAsync(
                new(outside.Root), context, cancellationToken));
        Assert.Equal(
            $"{nestedFile.Replace('\\', '/')}:1: needle nested" +
            Environment.NewLine +
            $"{outsideFile.Replace('\\', '/')}:2: needle",
            await grep.ExecuteAsync(
                new("needle", outside.Root), context, cancellationToken));

        Assert.Equal($"Edited '{outsideFile}'.",
            await edit.ExecuteAsync(
                new(outsideFile, "outside", "changed"),
                context, cancellationToken));
        Assert.Equal("changed hello\nneedle\n",
            await read.ExecuteAsync(new(outsideFile), context, cancellationToken));

        var createdFile = Path.Combine(outside.Root, "created.txt");
        Assert.Equal($"Wrote '{createdFile}'.",
            await write.ExecuteAsync(
                new(createdFile, "created"), context, cancellationToken));
        Assert.Equal("created", File.ReadAllText(createdFile));

        WriteFile("inside.txt", "inside");
        Assert.Equal("inside",
            await read.ExecuteAsync(new("inside.txt"), context, cancellationToken));
        Assert.Equal("changed hello\nneedle\n",
            await read.ExecuteAsync(
                new(Path.GetRelativePath(_workspace.Root, outsideFile)),
                context, cancellationToken));

        var noWorkspace = Context with { Workspace = "" };
        Assert.Equal("changed hello\nneedle\n",
            await read.ExecuteAsync(
                new(outsideFile), noWorkspace, cancellationToken));
        var standaloneFile = Path.Combine(outside.Root, "standalone.txt");
        await write.ExecuteAsync(
            new(standaloneFile, "standalone"), noWorkspace, cancellationToken);
        Assert.Equal("standalone", File.ReadAllText(standaloneFile));
    }

    [Fact]
    public async Task DangerFileToolsStillFollowFilesystemAccessRules()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var outside = new TestWorkspace();
        var outsideFile = Path.Combine(outside.Root, "blocked.txt");
        File.WriteAllText(outsideFile, "blocked");
        var pattern = outsideFile.Replace('\\', '/');
        var context = Context with
        {
            FileSystem = new AccessControlledFileSystem(
                new PhysicalFileSystem(),
                new FileSystemConfig
                {
                    Read = new() { Blacklist = [pattern] },
                    Write = new() { Blacklist = [pattern] }
                })
        };

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => new ReadDangerTool().ExecuteAsync(
                new(outsideFile), context, cancellationToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => new WriteDangerTool().ExecuteAsync(
                new(outsideFile, "changed"), context, cancellationToken));
        Assert.Equal("blocked", File.ReadAllText(outsideFile));
    }

    private void WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_workspace.Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private sealed class FakeFileSystem : IFileSystem
    {
        public const string Root = @"C:\workspace";

        private readonly Dictionary<string, byte[]> _files =
            new(StringComparer.OrdinalIgnoreCase)
            {
                [Path.Combine(Root, "notes.txt")] = Encoding.UTF8.GetBytes(
                    "hello\nworld\n"),
                [Path.Combine(Root, "sub", "match.txt")] = Encoding.UTF8.GetBytes(
                    "nothing")
            };
        private readonly HashSet<string> _directories =
            new(StringComparer.OrdinalIgnoreCase)
            {
                Root,
                Path.Combine(Root, "sub")
            };

        public bool FileExists(string path)
        {
            return _files.ContainsKey(path);
        }

        public bool DirectoryExists(string path)
        {
            return _directories.Contains(path);
        }

        public Stream OpenRead(string path)
        {
            return new MemoryStream(_files[path], writable: false);
        }

        public Stream OpenWrite(string path)
        {
            return new CommitStream(bytes => _files[path] = bytes);
        }

        public string ResolvePath(string path)
        {
            return path;
        }

        public string ResolvePath(string path, FileSystemAccess access)
        {
            return path;
        }

        public bool IsPathAllowed(string path, FileSystemAccess access)
        {
            return true;
        }

        public bool TryResolvePath(
            string path, FileSystemAccess access, out string fullPath)
        {
            fullPath = path;
            return true;
        }

        public IReadOnlyList<FileSystemEntry> ListDirectory(string path)
        {
            return [.. _files.Keys
                .Where(file => Path.GetDirectoryName(file) == path)
                .Select(file => new FileSystemEntry(
                    Path.GetFileName(file), IsDirectory: false))
                .Concat(_directories
                    .Where(directory => directory != Root &&
                        Path.GetDirectoryName(directory) == path)
                    .Select(directory => new FileSystemEntry(
                        Path.GetFileName(directory), IsDirectory: true)))];
        }

        public IEnumerable<string> EnumerateFiles(string path)
        {
            var prefix = path + Path.DirectorySeparatorChar;
            return _files.Keys.Where(file =>
                file.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        private sealed class CommitStream(Action<byte[]> commit) : MemoryStream
        {
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    commit(ToArray());
                }
                base.Dispose(disposing);
            }
        }
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
