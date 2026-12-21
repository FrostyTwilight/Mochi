using Mochi.Backend.Abstractions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Tests.FixtureTools;

public sealed class StateEchoTool : ITool
{
    public ToolDefinition Definition { get; } = new(
        "fixture_state_echo",
        "Returns the tool state and session context.",
        new JsonObject { ["type"] = "object" });

    public Task<string> ExecuteAsync(JsonElement arguments,
        ToolContext context, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(
            $"{context.State}|{context.SessionId}|{context.Workspace}");
    }
}

public sealed class SecondStateTool : ITool
{
    public ToolDefinition Definition { get; } = new(
        "fixture_second",
        "Returns the tool state.",
        new JsonObject { ["type"] = "object" });

    public Task<string> ExecuteAsync(JsonElement arguments,
        ToolContext context, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(context.State);
    }
}
