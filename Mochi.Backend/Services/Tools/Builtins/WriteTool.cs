using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class WriteTool : ToolBase<WriteTool.Arguments>
    {
        public sealed record Arguments(string Path, string Content);

        public override ToolDefinition Definition { get; } = new(
            "write",
            "Writes UTF-8 text to a file in the session workspace, " +
            "creating or overwriting it.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "path": {
                      "type": "string",
                      "description": "A path relative to the session workspace."
                    },
                    "content": {
                      "type": "string",
                      "description": "The complete text to write to the file."
                    }
                  },
                  "required": ["path", "content"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Write: true);

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(arguments.Content);
            var path = WorkspacePath.Resolve(
                context.Workspace, arguments.Path, context.FileSystem);
            using (var stream = context.FileSystem.OpenWrite(path))
            using (var writer = new StreamWriter(
                stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                await writer.WriteAsync(arguments.Content, cancellationToken);
            }
            return $"Wrote '{arguments.Path}'.";
        }
    }
}
