using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Backend.Services.Tools;
using Mochi.Protocol.Backend;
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
        var executor = new ToolExecutor(CreateRegistry(tool), metadata);

        var result = await executor.ExecuteAsync(new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallType = "function",
            ToolCallFuncName = tool.Definition.Name,
            ToolCallFuncArgs = """{"text":"hello","count":3}"""
        }, cancellationToken);

        Assert.Equal(file.SessionId, tool.Context!.SessionId);
        Assert.Equal(@"D:\projects\garden", tool.Context.Workspace);
        Assert.Equal("", tool.Context.State);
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
        var executor = new ToolExecutor(CreateRegistry(tool), metadata);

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
        services.Configure<MochiConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<SessionCatalogService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        return services.BuildServiceProvider();
    }

    private ToolRegistry CreateRegistry(params ITool[] tools)
    {
        var catalog = new ToolCatalog(Options.Create(
            new MochiConfig { DataRoot = _workspace.DataRoot }));
        return new(tools, catalog);
    }

    private sealed class StubTool(
        string name,
        string description = "Stub",
        JsonObject? parameters = null) : ITool
    {
        public ToolDefinition Definition { get; } = new(
            name, description, parameters ?? new JsonObject());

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

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
