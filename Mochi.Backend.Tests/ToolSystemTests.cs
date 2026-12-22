using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Commands;
using Mochi.Backend.Commands.Tools;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Backend.Services.Tools;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Tests;

public sealed class ToolSystemTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    [Fact]
    public void RegistryRejectsMissingAndDuplicateNames()
    {
        Assert.Throws<InvalidOperationException>(
            () => CreateRegistry(new StubTool("")));
        Assert.Throws<InvalidOperationException>(
            () => CreateRegistry(new StubTool("same"), new StubTool("same")));

        var registry = CreateRegistry(new StubTool("known"));
        var error = Assert.Throws<InvalidOperationException>(
            () => registry.Get("missing"));
        Assert.Contains("missing", error.Message);
    }

    [Fact]
    public async Task ToolsAreDisabledByDefaultAndCanBeToggledInBatches()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var registry = CreateRegistry(
            new StubTool("first"), new StubTool("second"));

        Assert.Empty(registry.CreateChatTools());
        var disabled = Assert.Throws<InvalidOperationException>(
            () => registry.Get("first"));
        Assert.Contains("disabled", disabled.Message);

        var enabled = (string[])(await new EnableToolCommand(registry).Execute(
            new EnableToolArgs(["first", "second"]),
            TextWriter.Null, cancellationToken))!;
        Assert.Equal(["first", "second"], enabled);
        Assert.Equal(["first", "second"], registry.CreateChatTools()
            .Select(tool => tool.Function!.Name));

        var remaining = (string[])(await new DisableToolCommand(registry).Execute(
            new DisableToolArgs(["first"]), TextWriter.Null,
            cancellationToken))!;
        Assert.Equal(["first"], remaining);
        Assert.Equal(["second"], registry.CreateChatTools()
            .Select(tool => tool.Function!.Name));
        Assert.Throws<InvalidOperationException>(() => registry.Get("first"));

        registry.SetEnabled(["first"], true);
        Assert.Equal(["first", "second"], registry.CreateChatTools()
            .Select(tool => tool.Function!.Name));
    }

    [Fact]
    public void InvalidToggleRequestsDoNotChangeEnabledTools()
    {
        var registry = CreateRegistry(
            new StubTool("first"), new StubTool("second"));
        registry.SetEnabled(["first"], true);

        Assert.Throws<ArgumentException>(
            () => registry.SetEnabled([], false));
        Assert.Throws<InvalidOperationException>(
            () => registry.SetEnabled(["first", "first"], false));
        var missing = Assert.Throws<InvalidOperationException>(
            () => registry.SetEnabled(["first", "missing"], false));
        Assert.Contains("missing", missing.Message);

        Assert.Equal(["first"], registry.CreateChatTools()
            .Select(tool => tool.Function!.Name));
    }

    [Fact]
    public async Task GetToolsReportsAllToolsAndTheirStatus()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var registry = CreateRegistry(
            new StubTool("first", "First tool", read: true),
            new StubTool("second", "Second tool",
                write: true, danger: true, shell: true));
        registry.SetEnabled(["second"], true);

        var tools = (ToolStatus[])(await new GetToolsCommand(registry).Execute(
            TextWriter.Null, cancellationToken))!;

        Assert.Equal(
            ["deepseek_read_url", "deepseek_web_search", "first", "second"],
            tools.Select(tool => tool.Name));
        var first = Assert.Single(tools, tool => tool.Name == "first");
        var second = Assert.Single(tools, tool => tool.Name == "second");
        Assert.Equal("First tool", first.Description);
        Assert.Equal("Second tool", second.Description);
        Assert.False(first.IsEnabled);
        Assert.True(second.IsEnabled);
        Assert.All(tools, tool => Assert.Equal("", tool.State));
        Assert.True(first.Read);
        Assert.False(first.Write);
        Assert.False(first.Danger);
        Assert.False(first.Shell);
        Assert.False(second.Read);
        Assert.True(second.Write);
        Assert.True(second.Danger);
        Assert.True(second.Shell);
        Assert.All(tools[..2], tool =>
        {
            Assert.False(tool.IsEnabled);
            Assert.True(tool.Read);
            Assert.False(tool.Write);
            Assert.False(tool.Danger);
            Assert.False(tool.Shell);
        });
    }

    [Fact]
    public void EnabledServerToolsUseDeepSeekToolTypesAndCannotRunLocally()
    {
        var registry = CreateRegistry(new StubTool("first"));
        registry.SetEnabled(["first", "deepseek_read_url", "deepseek_web_search"], true);

        var chatTools = registry.CreateChatTools();

        Assert.Collection(chatTools,
            tool =>
            {
                Assert.Equal("deepseek_read_url", tool.Type);
            },
            tool =>
            {
                Assert.Equal("deepseek_web_search", tool.Type);
            },
            tool =>
            {
                Assert.Equal("function", tool.Type);
                Assert.Equal("first", tool.Function!.Name);
            });
        var error = Assert.Throws<InvalidOperationException>(
            () => registry.Get("deepseek_web_search"));
        Assert.Contains("server-side", error.Message);
    }

    [Fact]
    public void ChatToolsPreserveDefinitionsAndCloneTheirParameters()
    {
        var parameters = new JsonObject
        {
            ["type"] = "object",
            ["description"] = "original"
        };
        var registry = CreateRegistry(
            new StubTool("zeta", "Last"),
            new StubTool("alpha", "First", parameters)
        );
        registry.SetEnabled(["zeta", "alpha"], true);

        var chatTools = registry.CreateChatTools();

        Assert.Equal(["alpha", "zeta"], chatTools.Select(tool => tool.Function!.Name));
        Assert.All(chatTools, tool => Assert.Equal("function", tool.Type));
        Assert.Equal("First", chatTools[0].Function!.Description);
        Assert.Equal("original",
            chatTools[0].Function!.Parameters!["description"]!.GetValue<string>());

        parameters["description"] = "changed source";
        chatTools[0].Function!.Parameters!["description"] = "changed request";
        var fresh = registry.CreateChatTools();
        Assert.Equal("original",
            fresh[0].Function!.Parameters!["description"]!.GetValue<string>());
    }

    [Fact]
    public async Task ExecutorPassesDeserializedArgumentsAndSessionContext()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var metadata = provider.GetRequiredService<SessionMetadataService>();
        var current = await metadata.GetAsync(cancellationToken);
        current.Workspace = @"D:\projects\garden";
        await metadata.SetAsync(current, cancellationToken);
        var tool = new RecordingTool();
        var registry = CreateRegistry(tool);
        registry.SetEnabled([tool.Definition.Name], true);
        var executor = new ToolExecutor(registry, metadata,
            new PhysicalFileSystem(), Options.Create(new BackendConfig()),
            new GlobalEventService(new BackendOutputService()));

        var result = await executor.ExecuteAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-7",
            ToolCallType = "function",
            ToolCallFuncName = tool.Definition.Name,
            ToolCallFuncArgs = """{"text":"hello","count":3}"""
        }, cancellationToken);

        Assert.Equal(file.SessionId, tool.Context!.SessionId);
        Assert.Equal(@"D:\projects\garden", tool.Context.Workspace);
        Assert.Equal("", tool.Context.State);
        Assert.Equal("call-7", tool.Context.ToolCallId);
        Assert.Equal(new RecordingTool.Arguments("hello", 3), tool.ReceivedArguments);
        Assert.Equal("hello:3", result);
    }

    [Fact]
    public async Task ExecutorRejectsUnsupportedToolcallsBeforeInvokingTool()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var metadata = provider.GetRequiredService<SessionMetadataService>();
        var tool = new RecordingTool();
        var registry = CreateRegistry(tool);
        registry.SetEnabled(["record"], true);
        var executor = new ToolExecutor(registry, metadata,
            new PhysicalFileSystem(), Options.Create(new BackendConfig()),
            new GlobalEventService(new BackendOutputService()));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(Call("missing", "{}"), cancellationToken));
        await Assert.ThrowsAnyAsync<JsonException>(
            () => executor.ExecuteAsync(Call("record", "{"), cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(Call("record", "[]"), cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(
                Call("record", "{}", "server"), cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => executor.ExecuteAsync(Call("", "{}"), cancellationToken));
        await Assert.ThrowsAnyAsync<JsonException>(
            () => executor.ExecuteAsync(Call("record", """{"count":1}"""),
                cancellationToken));

        Assert.Null(tool.Context);
    }

    [Fact]
    public async Task ExecutorExposesCustomEventEmitterToTools()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var metadata = provider.GetRequiredService<SessionMetadataService>();
        var output = new TestEventOutput();
        var events = new GlobalEventService(output.Output);
        var tool = new EmittingTool();
        var registry = CreateRegistry(tool);
        registry.SetEnabled(["emit_custom"], true);
        var executor = new ToolExecutor(registry, metadata,
            new PhysicalFileSystem(), Options.Create(new BackendConfig()), events);

        var result = await executor.ExecuteAsync(Call("emit_custom",
            """{"customType":"progress","customId":"call-1","customPayload":"50%"}"""),
            cancellationToken);

        Assert.Equal("emitted", result);
        Assert.True(output.TryDequeue(out var emitted));
        Assert.Equal(GlobalEvent.EventKind.Custom, emitted.Kind);
        Assert.Equal(file.SessionId, emitted.SessionId);
        Assert.Equal("progress", emitted.CustomType);
        Assert.Equal("call-1", emitted.CustomId);
        Assert.Equal("50%", emitted.CustomPayload);
        Assert.False(output.TryDequeue(out _));
    }

    private static Message Call(string name, string arguments,
        string? type = "function")
    {
        return new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallType = type,
            ToolCallFuncName = name,
            ToolCallFuncArgs = arguments
        };
    }

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.Configure<BackendConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<BackendOutputService>();
        services.AddSingleton<GlobalEventService>();
        services.AddSingleton<SessionCatalogService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        return services.BuildServiceProvider();
    }

    private ToolRegistry CreateRegistry(params ITool[] tools)
    {
        var catalog = new ToolCatalog(Options.Create(
            new BackendConfig { DataRoot = _workspace.DataRoot }));
        return new(tools, catalog, new ToolActivation());
    }

    private sealed class StubTool(
        string name,
        string description = "Stub",
        JsonObject? parameters = null,
        bool read = false,
        bool write = false,
        bool danger = false,
        bool shell = false) : ITool
    {
        public ToolDefinition Definition { get; } = new(
            name, description, parameters ?? new JsonObject(),
            read, write, danger, shell);

        public Task<string> ExecuteAsync(JsonElement arguments,
            ToolContext context, CancellationToken cancellationToken = default)
        {
            return Task.FromResult("ok");
        }
    }

    private sealed class RecordingTool : ToolBase<RecordingTool.Arguments>
    {
        public sealed record Arguments(string Text, int Count);

        public ToolContext? Context { get; private set; }
        public Arguments? ReceivedArguments { get; private set; }

        public override ToolDefinition Definition { get; } = new(
            "record", "Records the call.", new JsonObject { ["type"] = "object" });

        public override Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            ReceivedArguments = arguments;
            Context = context;
            return Task.FromResult($"{arguments.Text}:{arguments.Count}");
        }
    }

    private sealed class EmittingTool : ToolBase<EmittingTool.Arguments>
    {
        public sealed record Arguments(
            string CustomType, string CustomId, string CustomPayload);

        public override ToolDefinition Definition { get; } = new(
            "emit_custom", "Emits a custom event.", new JsonObject { ["type"] = "object" });

        public override Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            context.CustomEventEmitter.Emit(
                arguments.CustomType, arguments.CustomId, arguments.CustomPayload);
            return Task.FromResult("emitted");
        }
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
