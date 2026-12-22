using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Services.Tools.Builtins;
using Mochi.Backend.Services.Tools.Builtins.Web;
using Mochi.Client;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;
using System.ClientModel;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class FileSystemAccessTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    [Fact]
    public async Task SnapshotRoundTripsFileSystemAccessRules()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var snapshotPath = Path.Combine(_workspace.Root, "snapshot.json");
        var config = new BackendConfig
        {
            DataRoot = _workspace.DataRoot,
            FileSystem = new()
            {
                Read = new()
                {
                    Whitelist = [$"{GlobRoot}/src/**"],
                    Blacklist = ["**/.env"]
                },
                Write = new()
                {
                    Whitelist = [$"{GlobRoot}/out/**"],
                    Blacklist = [$"{GlobRoot}/out/locked.txt"]
                }
            }
        };

        await new BackendSnapshotService(snapshotPath).WriteAsync(
            config, cancellationToken);

        using var document = JsonDocument.Parse(
            await File.ReadAllTextAsync(snapshotPath, cancellationToken));
        var rules = document.RootElement
            .GetProperty("app").GetProperty("filesystem");
        Assert.Equal($"{GlobRoot}/src/**", Assert.Single(rules
            .GetProperty("read").GetProperty("whitelist").EnumerateArray())
            .GetString());
        Assert.Equal("**/.env", Assert.Single(rules
            .GetProperty("read").GetProperty("blacklist").EnumerateArray())
            .GetString());
        Assert.Equal($"{GlobRoot}/out/**", Assert.Single(rules
            .GetProperty("write").GetProperty("whitelist").EnumerateArray())
            .GetString());
        Assert.Equal($"{GlobRoot}/out/locked.txt", Assert.Single(rules
            .GetProperty("write").GetProperty("blacklist").EnumerateArray())
            .GetString());

        var restored = document.RootElement.GetProperty("app")
            .Deserialize<BackendConfig>(
                new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal([$"{GlobRoot}/src/**"],
            restored.FileSystem.Read.Whitelist);
        Assert.Equal(["**/.env"], restored.FileSystem.Read.Blacklist);
        Assert.Equal([$"{GlobRoot}/out/**"],
            restored.FileSystem.Write.Whitelist);
        Assert.Equal([$"{GlobRoot}/out/locked.txt"],
            restored.FileSystem.Write.Blacklist);
    }

    [Fact]
    public async Task ReadRulesFilterDirectoryListingsAndGrep()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("src/ok.txt", "needle ok\n");
        WriteFile("src/blocked.txt", "needle blocked\n");
        WriteFile("src/.env", "needle secret\n");
        WriteFile("other.txt", "needle other\n");
        var fileSystem = new AccessControlledFileSystem(
            new PhysicalFileSystem(),
            new FileSystemConfig
            {
                Read = new()
                {
                    Whitelist = [GlobRoot, $"{GlobRoot}/src/**"],
                    Blacklist = ["**/blocked.txt", "**/.env"]
                }
            });
        var context = new ToolContext(
            "session", _workspace.Root, "", fileSystem,
            new TestCustomEventEmitter());
        var read = new ReadTool();
        var listdir = new ListDirTool();
        var grep = new GrepTool();

        var content = await read.ExecuteAsync(
            new("src/ok.txt"), context, cancellationToken);
        var rootEntries = await listdir.ExecuteAsync(
            new("."), context, cancellationToken);
        var sourceEntries = await listdir.ExecuteAsync(
            new("src"), context, cancellationToken);
        var matches = await grep.ExecuteAsync(
            new("needle", "src"), context, cancellationToken);

        Assert.Equal("needle ok\n", content);
        Assert.Equal("src/", rootEntries);
        Assert.Equal("ok.txt", sourceEntries);
        Assert.Equal("src/ok.txt:1: needle ok", matches);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => read.ExecuteAsync(
                new("src/blocked.txt"), context, cancellationToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => read.ExecuteAsync(
                new("src/.env"), context, cancellationToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => read.ExecuteAsync(
                new("other.txt"), context, cancellationToken));
    }

    [Fact]
    public async Task ToolExecutorAppliesConfiguredFilesystemRules()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("src/ok.txt", "allowed");
        WriteFile("other.txt", "denied");
        var config = new BackendConfig
        {
            DataRoot = _workspace.DataRoot,
            FileSystem = new()
            {
                Read = new() { Whitelist = [$"{GlobRoot}/src/**"] }
            }
        };
        await using var provider = CreateProvider(config);
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var metadata = provider.GetRequiredService<SessionMetadataService>();
        var current = await metadata.GetAsync(cancellationToken);
        current.Workspace = _workspace.Root;
        await metadata.SetAsync(current, cancellationToken);
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["read"], true);
        var executor = provider.GetRequiredService<ToolExecutor>();

        var result = await executor.ExecuteAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallType = "function",
            ToolCallFuncName = "read",
            ToolCallFuncArgs = """{"path":"src/ok.txt"}"""
        }, cancellationToken);

        Assert.Equal("allowed", result);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => executor.ExecuteAsync(new Message
            {
                Kind = Message.MessageKind.Toolcall,
                ToolCallType = "function",
                ToolCallFuncName = "read",
                ToolCallFuncArgs = """{"path":"other.txt"}"""
            }, cancellationToken));
    }

    [Fact]
    public async Task SymlinksAreMatchedByTheirResolvedTargets()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var outside = new TestWorkspace();
        WriteFile("src/allowed.txt", "needle allowed\n");
        WriteFile("other/target.txt", "needle other\n");
        var outsideFile = Path.Combine(outside.Root, "secret.txt");
        File.WriteAllText(outsideFile, "needle secret\n");
        File.CreateSymbolicLink(
            Path.Combine(_workspace.Root, "alias-allowed.txt"),
            Path.Combine(_workspace.Root, "src", "allowed.txt"));
        File.CreateSymbolicLink(
            Path.Combine(_workspace.Root, "src", "alias-other.txt"),
            Path.Combine(_workspace.Root, "other", "target.txt"));
        File.CreateSymbolicLink(
            Path.Combine(_workspace.Root, "src", "escape-file.txt"),
            outsideFile);
        Directory.CreateSymbolicLink(
            Path.Combine(_workspace.Root, "escape-dir"), outside.Root);

        var config = new FileSystemConfig
        {
            Read = new()
            {
                Whitelist = [GlobRoot, $"{GlobRoot}/src/**"]
            }
        };
        var fileSystem = new AccessControlledFileSystem(
            new PhysicalFileSystem(), config);
        var context = new ToolContext(
            "session", _workspace.Root, "", fileSystem,
            new TestCustomEventEmitter());
        var read = new ReadTool();
        var listdir = new ListDirTool();
        var grep = new GrepTool();

        var aliasContent = await read.ExecuteAsync(
            new("alias-allowed.txt"), context, cancellationToken);
        var listing = await listdir.ExecuteAsync(
            new("."), context, cancellationToken);
        var matches = await grep.ExecuteAsync(
            new("needle", "."), context, cancellationToken);

        Assert.Equal("needle allowed\n", aliasContent);
        Assert.Equal(
            $"alias-allowed.txt{Environment.NewLine}src/", listing);
        Assert.Equal("src/allowed.txt:1: needle allowed", matches);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => read.ExecuteAsync(
                new("src/alias-other.txt"), context, cancellationToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => read.ExecuteAsync(
                new("src/escape-file.txt"), context, cancellationToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => listdir.ExecuteAsync(new("escape-dir"), context,
                cancellationToken));

        var blockedFileSystem = new AccessControlledFileSystem(
            new PhysicalFileSystem(),
            new FileSystemConfig
            {
                Read = new()
                {
                    Whitelist = [GlobRoot, $"{GlobRoot}/src/**"],
                    Blacklist = [$"{GlobRoot}/src/allowed.txt"]
                }
            });
        var blockedContext = new ToolContext(
            "session", _workspace.Root, "", blockedFileSystem,
            new TestCustomEventEmitter());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => read.ExecuteAsync(
                new("alias-allowed.txt"), blockedContext, cancellationToken));

        var unrestricted = new AccessControlledFileSystem(
            new PhysicalFileSystem(), new FileSystemConfig());
        var allMatches = await grep.ExecuteAsync(
            new("needle", "."),
            new ToolContext("session", _workspace.Root, "", unrestricted,
                new TestCustomEventEmitter()),
            cancellationToken);
        Assert.Contains("needle secret", allMatches);
        Assert.DoesNotContain("escape-dir", allMatches);
    }

    [Fact]
    public async Task WorkspaceRootCanBeASymlink()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("src/ok.txt", "content");
        using var holder = new TestWorkspace();
        var linkRoot = Path.Combine(holder.Root, "workspace-link");
        Directory.CreateSymbolicLink(linkRoot, _workspace.Root);
        try
        {
            var fileSystem = new AccessControlledFileSystem(
                new PhysicalFileSystem(),
                new FileSystemConfig
                {
                    Read = new()
                    {
                        Whitelist = [GlobRoot, $"{GlobRoot}/src/**"]
                    }
                });
            var context = new ToolContext(
                "session", linkRoot, "", fileSystem,
                new TestCustomEventEmitter());

            var content = await new ReadTool().ExecuteAsync(
                new("src/ok.txt"), context, cancellationToken);
            var listing = await new ListDirTool().ExecuteAsync(
                new("."), context, cancellationToken);

            Assert.Equal("content", content);
            Assert.Equal("src/", listing);
        }
        finally
        {
            Directory.Delete(linkRoot);
        }
    }

    [Fact]
    public void WriteRulesControlOpenWrite()
    {
        Directory.CreateDirectory(Path.Combine(_workspace.Root, "out"));
        Directory.CreateDirectory(Path.Combine(_workspace.Root, "src"));
        var fileSystem = new AccessControlledFileSystem(
            new PhysicalFileSystem(),
            new FileSystemConfig
            {
                Write = new()
                {
                    Whitelist = ["out/**"],
                    Blacklist = ["out/blocked.txt"]
                }
            });

        using (var stream = fileSystem.OpenWrite(
            Path.Combine(_workspace.Root, "out", "ok.txt")))
        {
            stream.Write("written"u8);
        }
        Assert.Equal("written", File.ReadAllText(
            Path.Combine(_workspace.Root, "out", "ok.txt")));

        Assert.Throws<UnauthorizedAccessException>(
            () => fileSystem.OpenWrite(
                Path.Combine(_workspace.Root, "out", "blocked.txt")));
        Assert.Throws<UnauthorizedAccessException>(
            () => fileSystem.OpenWrite(
                Path.Combine(_workspace.Root, "src", "not-allowed.txt")));

        var unrestricted = new AccessControlledFileSystem(
            new PhysicalFileSystem(), new FileSystemConfig());
        using var allowed = unrestricted.OpenWrite(
            Path.Combine(_workspace.Root, "src", "allowed.txt"));
    }

    [Fact]
    public void ToolsCanCheckAndResolvePathsByPurpose()
    {
        WriteFile("src/ok.txt", "ok");
        Directory.CreateDirectory(Path.Combine(_workspace.Root, "out"));
        var source = Path.Combine(_workspace.Root, "src", "ok.txt");
        var alias = Path.Combine(_workspace.Root, "alias.txt");
        File.CreateSymbolicLink(alias, source);
        var output = Path.Combine(_workspace.Root, "out", "new.txt");
        var fileSystem = new AccessControlledFileSystem(
            new PhysicalFileSystem(),
            new FileSystemConfig
            {
                Read = new()
                {
                    Whitelist = [GlobRoot, $"{GlobRoot}/src/**"]
                },
                Write = new()
                {
                    Whitelist = [$"{GlobRoot}/out/**"]
                }
            });

        Assert.True(fileSystem.IsPathAllowed(source, FileSystemAccess.Read));
        Assert.False(fileSystem.IsPathAllowed(source, FileSystemAccess.Write));
        Assert.True(fileSystem.TryResolvePath(
            alias, FileSystemAccess.Read, out var resolvedSource));
        Assert.Equal(Path.GetFullPath(source), resolvedSource);
        Assert.Equal(Path.GetFullPath(source),
            fileSystem.ResolvePath(alias, FileSystemAccess.Read));

        Assert.False(fileSystem.IsPathAllowed(output, FileSystemAccess.Read));
        Assert.True(fileSystem.IsPathAllowed(output, FileSystemAccess.Write));
        Assert.True(fileSystem.TryResolvePath(
            output, FileSystemAccess.Write, out var resolvedOutput));
        Assert.Equal(Path.GetFullPath(output), resolvedOutput);
        Assert.Equal(Path.GetFullPath(output),
            fileSystem.ResolvePath(output, FileSystemAccess.Write));
        Assert.Throws<UnauthorizedAccessException>(
            () => fileSystem.ResolvePath(source, FileSystemAccess.Write));
        Assert.Throws<UnauthorizedAccessException>(
            () => fileSystem.ResolvePath(output, FileSystemAccess.Read));

        Assert.False(fileSystem.TryResolvePath(
            source, FileSystemAccess.Write, out var deniedPath));
        Assert.Equal("", deniedPath);
        Assert.False(fileSystem.TryResolvePath(
            output, FileSystemAccess.Read, out var deniedReadPath));
        Assert.Equal("", deniedReadPath);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => fileSystem.IsPathAllowed(
                source, (FileSystemAccess)int.MaxValue));

        Assert.False(fileSystem.TryResolvePath(
            "bad\0path", FileSystemAccess.Read, out var invalidPath));
        Assert.Equal("", invalidPath);
        Assert.Throws<ArgumentException>(
            () => fileSystem.IsPathAllowed(
                "bad\0path", FileSystemAccess.Read));
    }

    [Fact]
    public async Task EditRequiresReadAndWriteRules()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        WriteFile("src/ok.txt", "old");
        WriteFile("src/no-write.txt", "old");
        WriteFile("src/no-read.txt", "old");
        var context = new ToolContext(
            "session", _workspace.Root, "",
            new AccessControlledFileSystem(
                new PhysicalFileSystem(),
                new FileSystemConfig
                {
                    Read = new()
                    {
                        Whitelist = [$"{GlobRoot}/src/**"],
                        Blacklist = [$"{GlobRoot}/src/no-read.txt"]
                    },
                    Write = new()
                    {
                        Whitelist = [$"{GlobRoot}/src/**"],
                        Blacklist = [$"{GlobRoot}/src/no-write.txt"]
                    }
                }),
            new TestCustomEventEmitter());
        var edit = new EditTool();

        await edit.ExecuteAsync(
            new("src/ok.txt", "old", "new"), context, cancellationToken);

        Assert.Equal("new", File.ReadAllText(
            Path.Combine(_workspace.Root, "src", "ok.txt")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => edit.ExecuteAsync(
                new("src/no-write.txt", "old", "new"), context,
                cancellationToken));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => edit.ExecuteAsync(
                new("src/no-read.txt", "old", "new"), context,
                cancellationToken));
        Assert.Equal("old", File.ReadAllText(
            Path.Combine(_workspace.Root, "src", "no-write.txt")));
        Assert.Equal("old", File.ReadAllText(
            Path.Combine(_workspace.Root, "src", "no-read.txt")));
    }

    [Fact]
    public async Task WriteToolFollowsWriteRules()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(Path.Combine(_workspace.Root, "out"));
        Directory.CreateDirectory(Path.Combine(_workspace.Root, "src"));
        var context = new ToolContext(
            "session", _workspace.Root, "",
            new AccessControlledFileSystem(
                new PhysicalFileSystem(),
                new FileSystemConfig
                {
                    Read = new() { Whitelist = [$"{GlobRoot}/src/**"] },
                    Write = new() { Whitelist = [$"{GlobRoot}/out/**"] }
                }),
            new TestCustomEventEmitter());
        var write = new WriteTool();

        await write.ExecuteAsync(
            new("out/new.txt", "new"), context, cancellationToken);

        Assert.Equal("new", File.ReadAllText(
            Path.Combine(_workspace.Root, "out", "new.txt")));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => write.ExecuteAsync(
                new("src/denied.txt", "denied"), context, cancellationToken));
        Assert.False(File.Exists(
            Path.Combine(_workspace.Root, "src", "denied.txt")));
    }

    [Fact]
    public void MatchingPathsOutsideWorkspaceAreAllowed()
    {
        using var outside = new TestWorkspace();
        var outsideFile = Path.Combine(outside.Root, "outside.txt");
        File.WriteAllText(outsideFile, "outside");
        var outsideGlob = outsideFile.Replace('\\', '/');
        var unrestricted = new AccessControlledFileSystem(
            new PhysicalFileSystem(), new FileSystemConfig());
        var allowed = new AccessControlledFileSystem(
            new PhysicalFileSystem(),
            new FileSystemConfig
            {
                Read = new() { Whitelist = [outsideGlob] }
            });
        var blocked = new AccessControlledFileSystem(
            new PhysicalFileSystem(),
            new FileSystemConfig
            {
                Read = new() { Blacklist = [outsideGlob] }
            });

        using (var reader = new StreamReader(unrestricted.OpenRead(outsideFile)))
        {
            Assert.Equal("outside", reader.ReadToEnd());
        }
        using (var reader = new StreamReader(allowed.OpenRead(outsideFile)))
        {
            Assert.Equal("outside", reader.ReadToEnd());
        }
        Assert.Throws<UnauthorizedAccessException>(
            () => blocked.OpenRead(outsideFile));
    }

    private string GlobRoot => _workspace.Root.Replace('\\', '/');

    private void WriteFile(string relativePath, string content)
    {
        var path = Path.Combine(_workspace.Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static ServiceProvider CreateProvider(BackendConfig config)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<BackendConfig>>(Options.Create(config));
        services.AddSingleton<SessionCatalogService>();
        services.AddSingleton<BackendOutputService>();
        services.AddSingleton<GlobalEventService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        services.AddSingleton<ToolCatalog>();
        services.AddTools();
        services.AddSingleton(new ApiKeyCredential("sk-test"));
        services.AddSingleton<WebToolClient>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddSingleton<ToolActivation>();
        services.AddScoped<ToolRegistry>();
        services.AddScoped<ToolExecutor>();
        return services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
