using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal class WriteTool : ToolBase<WriteTool.Arguments>
    {
        private readonly bool _allowOutsideWorkspace;

        public WriteTool()
            : this("write",
                "Writes UTF-8 text to a file in the session workspace, " +
                "creating or overwriting it.",
                "A path relative to the session workspace.", false)
        {
        }

        protected WriteTool(string name, string description,
            string pathDescription, bool allowOutsideWorkspace)
        {
            _allowOutsideWorkspace = allowOutsideWorkspace;
            var parameters = JsonNode.Parse(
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
                """)!.AsObject();
            parameters["properties"]!["path"]!["description"] = pathDescription;
            Definition = new(name, description, parameters,
                Write: true, Danger: allowOutsideWorkspace);
        }

        public sealed record Arguments(string Path, string Content);

        public override ToolDefinition Definition { get; }

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(arguments.Content);
            var path = _allowOutsideWorkspace
                ? WorkspacePath.ResolveAny(
                    context.Workspace, arguments.Path, context.FileSystem)
                : WorkspacePath.Resolve(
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
