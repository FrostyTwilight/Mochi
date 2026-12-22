using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal class ReadTool : ToolBase<ReadTool.Arguments>
    {
        private readonly bool _allowOutsideWorkspace;

        public ReadTool()
            : this("read",
                "Reads a UTF-8 text file from the session workspace.",
                "A path relative to the session workspace.", false)
        {
        }

        protected ReadTool(string name, string description,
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
                    }
                  },
                  "required": ["path"],
                  "additionalProperties": false
                }
                """)!.AsObject();
            parameters["properties"]!["path"]!["description"] = pathDescription;
            Definition = new(name, description, parameters,
                Read: true, Danger: allowOutsideWorkspace);
        }

        public sealed record Arguments(string Path);

        public override ToolDefinition Definition { get; }

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            var path = _allowOutsideWorkspace
                ? WorkspacePath.ResolveAny(
                    context.Workspace, arguments.Path, context.FileSystem)
                : WorkspacePath.Resolve(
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
