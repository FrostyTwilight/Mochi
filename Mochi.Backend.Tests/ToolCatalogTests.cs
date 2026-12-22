using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Services.Tools.Builtins.Web;
using Mochi.Backend.Tests.FixtureTools;
using Mochi.Client;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;
using System.ClientModel;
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
                "deepseek_read_url", "deepseek_read_url_local",
                "deepseek_web_search", "deepseek_web_search_local", "echo",
                "edit", "edit_danger", "fixture_second", "fixture_state_echo",
                "fixture_wait", "grep", "grep_danger", "js", "listdir",
                "listdir_danger", "read", "read_danger", "shell", "webfetch",
                "write", "write_danger"
            ],
            initialStatuses.Select(tool => tool.Name));
        Assert.All(initialStatuses, tool => Assert.False(tool.IsEnabled));
        var states = initialStatuses.ToDictionary(tool => tool.Name, tool => tool.State);
        Assert.Equal("", states["echo"]);
        Assert.Equal("", states["edit"]);
        Assert.Equal("custom: \"state\"", states["fixture_second"]);
        Assert.Equal("custom: \"state\"", states["fixture_state_echo"]);
        Assert.Equal("custom: \"state\"", states["fixture_wait"]);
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
                "deepseek_read_url", "deepseek_read_url_local",
                "deepseek_web_search", "deepseek_web_search_local", "echo",
                "edit", "edit_danger", "fixture_second", "fixture_state_echo",
                "fixture_wait", "grep", "grep_danger", "js", "listdir",
                "listdir_danger", "read", "read_danger", "shell", "webfetch",
                "write", "write_danger"
            ],
            toolStatuses.Select(tool => tool.GetProperty("Name").GetString()));
        var statuses = toolStatuses.ToDictionary(
            tool => tool.GetProperty("Name").GetString()!, tool => tool);
        Assert.True(statuses["echo"].GetProperty("IsEnabled").GetBoolean());
        Assert.False(statuses["edit"].GetProperty("IsEnabled").GetBoolean());
        Assert.False(statuses["fixture_second"].GetProperty("IsEnabled").GetBoolean());
        Assert.True(statuses["fixture_state_echo"].GetProperty("IsEnabled").GetBoolean());
        Assert.All(
            statuses.Where(pair => pair.Key is not ("echo" or "fixture_state_echo")),
            pair => Assert.False(pair.Value.GetProperty("IsEnabled").GetBoolean()));
        Assert.Equal("", statuses["echo"].GetProperty("State").GetString());
        Assert.Equal("", statuses["edit"].GetProperty("State").GetString());
        Assert.Equal("from-snapshot",
            statuses["fixture_second"].GetProperty("State").GetString());
        Assert.Equal("from-snapshot",
            statuses["fixture_state_echo"].GetProperty("State").GetString());
        Assert.Equal("from-snapshot",
            statuses["fixture_wait"].GetProperty("State").GetString());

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
        services.AddSingleton(new ApiKeyCredential("sk-test"));
        services.AddSingleton<WebToolClient>();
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
