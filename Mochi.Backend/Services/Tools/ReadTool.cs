using Mochi.Backend.Abstractions;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools
{
    internal sealed class ReadTool : ToolBase<ReadTool.Arguments>
    {
        public sealed record Arguments(string Path);

        public override ToolDefinition Definition { get; } = new(
            "read",
            "Reads a UTF-8 text file from the session workspace.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "path": {
                      "type": "string",
                      "description": "A path relative to the session workspace."
                    }
                  },
                  "required": ["path"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Read: true);

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            var path = WorkspacePath.Resolve(context.Workspace, arguments.Path);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"File '{arguments.Path}' was not found.", path);
            }
            return await File.ReadAllTextAsync(path, cancellationToken);
        }
    }
}
