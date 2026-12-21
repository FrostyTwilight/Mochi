using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Tests.FixtureTools;
using Mochi.Client;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;
using System.Security.Cryptography;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class ToolCatalogTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();
    private readonly string _snapshotPath;

    public ToolCatalogTests()
    {
        _snapshotPath = Path.Combine(_workspace.Root, "mochi.backend.conf.json");
    }

    [Fact]
    public async Task ConfiguredToolGroupLoadsOnFirstUseAndReceivesCustomState()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var config = new BackendConfig
        {
            DataRoot = _workspace.DataRoot,
            Tools =
            [
                new()
                {
                    Assembly = typeof(StateEchoTool).Assembly.Location,
                    Sha = GetFixtureSha(),
                    State = "custom: \"state\""
                }
            ]
        };
        await new BackendSnapshotService(_snapshotPath).WriteAsync(
            config, cancellationToken);
        await using var provider = CreateProvider(ReadSnapshotConfig());

        var registry = provider.GetRequiredService<ToolRegistry>();
        var initialStatuses = registry.GetTools();
        Assert.Equal(
            [
                "echo", "edit", "fixture_second", "fixture_state_echo",
                "fixture_wait", "grep", "listdir", "read", "write"
            ],
            initialStatuses.Select(tool => tool.Name));
        Assert.All(initialStatuses, tool => Assert.False(tool.IsEnabled));
        Assert.Equal("", initialStatuses[0].State);
        Assert.Equal("", initialStatuses[1].State);
        Assert.Equal("custom: \"state\"", initialStatuses[2].State);
        Assert.Equal("custom: \"state\"", initialStatuses[3].State);
        Assert.Equal("custom: \"state\"", initialStatuses[4].State);
        registry.SetEnabled(
            ["echo", "fixture_second", "fixture_state_echo"], true);
        Assert.Single(ReadSnapshotTools());
        var names = registry.CreateChatTools()
            .Select(tool => tool.Function!.Name)
            .ToArray();
        Assert.Equal(["echo", "fixture_second", "fixture_state_echo"], names);

        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var metadata = provider.GetRequiredService<SessionMetadataService>();
        var sessionMetadata = await metadata.GetAsync(cancellationToken);
        sessionMetadata.Workspace = @"D:\projects\garden";
        await metadata.SetAsync(sessionMetadata, cancellationToken);
        var executor = provider.GetRequiredService<ToolExecutor>();

        var result = await executor.ExecuteAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallType = "function",
            ToolCallFuncName = "fixture_state_echo",
            ToolCallFuncArgs = "{}"
        }, cancellationToken);

        Assert.Equal(
            $"custom: \"state\"|{file.SessionId}|D:\\projects\\garden",
            result);
    }

    [Fact]
    public async Task InvalidAssemblyShaIsOnlyCheckedOnFirstUse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var config = new BackendConfig
        {
            DataRoot = _workspace.DataRoot,
            Tools =
            [
                new()
                {
                    Assembly = typeof(StateEchoTool).Assembly.Location,
                    Sha = "00",
                    State = "state"
                }
            ]
        };
        await new BackendSnapshotService(_snapshotPath).WriteAsync(
            config, cancellationToken);
        await using var provider = CreateProvider(ReadSnapshotConfig());

        var registry = provider.GetRequiredService<ToolRegistry>();
        var error = Assert.Throws<InvalidOperationException>(
            () => registry.CreateChatTools());

        Assert.Contains("SHA-256", error.Message);
        Assert.Equal("00", ReadSnapshotTools().Single().Sha);
    }

    [Fact]
    public async Task AssemblyWithoutToolsFailsOnFirstUse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var assemblyPath = typeof(BackendConfig).Assembly.Location;
        var config = new BackendConfig
        {
            DataRoot = _workspace.DataRoot,
            Tools =
            [
                new()
                {
                    Assembly = assemblyPath,
                    Sha = GetSha(assemblyPath),
                    State = "empty"
                }
            ]
        };
        await new BackendSnapshotService(_snapshotPath).WriteAsync(
            config, cancellationToken);
        await using var provider = CreateProvider(ReadSnapshotConfig());

        var registry = provider.GetRequiredService<ToolRegistry>();
        var error = Assert.Throws<InvalidOperationException>(
            () => registry.CreateChatTools());

        Assert.Contains("no ITool types", error.Message);
    }

    [Fact]
    public async Task BackendLoadsConfiguredToolOnFirstChat()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        var toolConfig = new ToolConfig
        {
            Assembly = typeof(StateEchoTool).Assembly.Location,
            Sha = GetFixtureSha(),
            State = "from-snapshot"
        };
        await using var backend = BackendProcess.Start(
            workspace, model.BaseUrl, [toolConfig]);
        await backend.SendAsync("CreateSession");
        Assert.Equal(1, (await backend.SendAsync(
            "EnableTool", "echo", "fixture_state_echo"))
            .GetProperty("ok").GetInt32());
        var tools = await backend.SendAsync("GetTools");
        var toolStatuses = tools.GetProperty("result").EnumerateArray().ToArray();
        Assert.Equal(
            [
                "echo", "edit", "fixture_second", "fixture_state_echo",
                "fixture_wait", "grep", "listdir", "read", "write"
            ],
            toolStatuses.Select(tool => tool.GetProperty("Name").GetString()));
        Assert.True(toolStatuses[0].GetProperty("IsEnabled").GetBoolean());
        Assert.False(toolStatuses[1].GetProperty("IsEnabled").GetBoolean());
        Assert.False(toolStatuses[2].GetProperty("IsEnabled").GetBoolean());
        Assert.True(toolStatuses[3].GetProperty("IsEnabled").GetBoolean());
        Assert.All(toolStatuses[4..],
            tool => Assert.False(tool.GetProperty("IsEnabled").GetBoolean()));
        Assert.Equal("", toolStatuses[0].GetProperty("State").GetString());
        Assert.Equal("", toolStatuses[1].GetProperty("State").GetString());
        Assert.Equal("from-snapshot",
            toolStatuses[2].GetProperty("State").GetString());
        Assert.Equal("from-snapshot",
            toolStatuses[3].GetProperty("State").GetString());
        Assert.Equal("from-snapshot",
            toolStatuses[4].GetProperty("State").GetString());

        await backend.SendAsync("UserAsk", "hello");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (model.RequestCount == 0)
        {
            Assert.True(DateTime.UtcNow < deadline,
                "The model did not receive the chat request in time.");
            await Task.Delay(25, cancellationToken);
        }

        using var request = JsonDocument.Parse(model.RequestBodies[0]);
        var names = request.RootElement
            .GetProperty("tools")
            .EnumerateArray()
            .Select(tool => tool.GetProperty("function").GetProperty("name").GetString()!)
            .ToArray();
        Assert.Equal(["echo", "fixture_state_echo"], names);
    }

    private ServiceProvider CreateProvider(BackendConfig config)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOptions<BackendConfig>>(Options.Create(config));
        services.AddSingleton<ToolCatalog>();
        services.AddTools();
        services.AddSingleton<ToolActivation>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddScoped<ToolRegistry>();
        services.AddScoped<ToolExecutor>();
        services.AddSingleton<SessionCatalogService>();
        services.AddSingleton<BackendOutputService>();
        services.AddSingleton<GlobalEventService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        return services.BuildServiceProvider();
    }

    private BackendConfig ReadSnapshotConfig()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(_snapshotPath));
        return document.RootElement.GetProperty("app").Deserialize<BackendConfig>(
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }

    private ToolConfig[] ReadSnapshotTools()
    {
        return [.. ReadSnapshotConfig().Tools];
    }

    private static string GetFixtureSha()
    {
        return GetSha(typeof(StateEchoTool).Assembly.Location);
    }

    private static string GetSha(string path)
    {
        return Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
