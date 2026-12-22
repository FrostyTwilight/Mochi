using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal class ListDirTool : ToolBase<ListDirTool.Arguments>
    {
        private readonly bool _allowOutsideWorkspace;

        public ListDirTool()
            : this("listdir",
                "Lists the immediate entries of a directory in the session workspace.",
                "A directory path relative to the session workspace.", false)
        {
        }

        protected ListDirTool(string name, string description,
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
                      "description": "A directory path relative to the session workspace."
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

        public override Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = _allowOutsideWorkspace
                ? WorkspacePath.ResolveAny(
                    context.Workspace, arguments.Path, context.FileSystem)
                : WorkspacePath.Resolve(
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
