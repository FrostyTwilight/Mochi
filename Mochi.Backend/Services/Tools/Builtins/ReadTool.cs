using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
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
            var path = WorkspacePath.Resolve(
                context.Workspace, arguments.Path, context.FileSystem);
            if (!context.FileSystem.FileExists(path))
            {
                throw new FileNotFoundException(
                    $"File '{arguments.Path}' was not found.", path);
            }
            using var stream = context.FileSystem.OpenRead(path);
            using var reader = new StreamReader(
                stream, detectEncodingFromByteOrderMarks: true);
            return await reader.ReadToEndAsync(cancellationToken);
        }
    }
}
