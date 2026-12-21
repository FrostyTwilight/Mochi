using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Abstractions
{
    public interface ITool
    {
        ToolDefinition Definition { get; }

        Task<string> ExecuteAsync(JsonElement arguments, ToolContext context,
            CancellationToken cancellationToken = default);
    }

    public sealed record ToolDefinition(
        string Name,
        string Description,
        JsonObject Parameters);

    public sealed record ToolContext(
        string SessionId,
        string Workspace,
        string State);
}
