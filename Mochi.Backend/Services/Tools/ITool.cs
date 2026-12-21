using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools
{
    internal interface ITool
    {
        ToolDefinition Definition { get; }

        Task<string> ExecuteAsync(JsonElement arguments, ToolContext context,
            CancellationToken cancellationToken = default);
    }

    internal sealed record ToolDefinition(
        string Name,
        string Description,
        JsonObject Parameters);

    internal sealed record ToolContext(string SessionId, string Workspace);
}
