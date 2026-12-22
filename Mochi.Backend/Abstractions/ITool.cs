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
        JsonObject Parameters,
        bool Read = false,
        bool Write = false,
        bool Danger = false,
        bool Shell = false);

    public sealed record ToolContext(
        string SessionId,
        string Workspace,
        string State,
        IFileSystem FileSystem,
        ICustomEventEmitter CustomEventEmitter,
        string ToolCallId = "");
}
