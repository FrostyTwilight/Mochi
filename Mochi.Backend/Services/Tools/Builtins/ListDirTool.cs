using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class ListDirTool : ToolBase<ListDirTool.Arguments>
    {
        public sealed record Arguments(string Path);

        public override ToolDefinition Definition { get; } = new(
            "listdir",
            "Lists the immediate entries of a directory in the session workspace.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "path": {
                      "type": "string",
                      "description": "A directory path relative to the session workspace."
                    }
                  },
                  "required": ["path"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Read: true);

        public override Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = WorkspacePath.Resolve(
                context.Workspace, arguments.Path, context.FileSystem);
            if (!context.FileSystem.DirectoryExists(path))
            {
                throw new DirectoryNotFoundException(
                    $"Directory '{arguments.Path}' was not found.");
            }

            var entries = context.FileSystem.ListDirectory(path)
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(entry => entry.IsDirectory
                    ? entry.Name + "/"
                    : entry.Name);
            return Task.FromResult(string.Join(Environment.NewLine, entries));
        }
    }
}
