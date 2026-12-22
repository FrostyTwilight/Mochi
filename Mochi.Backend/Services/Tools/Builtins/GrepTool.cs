using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class GrepTool : ToolBase<GrepTool.Arguments>
    {
        public sealed record Arguments(string Pattern, string Path);

        public override ToolDefinition Definition { get; } = new(
            "grep",
            "Searches files in the session workspace with a .NET regular expression.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "pattern": {
                      "type": "string",
                      "description": "A .NET regular expression matched against each line."
                    },
                    "path": {
                      "type": "string",
                      "description": "A file or directory path relative to the session workspace."
                    }
                  },
                  "required": ["pattern", "path"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Read: true);

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            var fileSystem = context.FileSystem;
            var root = fileSystem.ResolvePath(
                WorkspacePath.GetRoot(context.Workspace, fileSystem));
            var target = fileSystem.ResolvePath(WorkspacePath.Resolve(
                context.Workspace, arguments.Path, fileSystem));
            var regex = new Regex(arguments.Pattern, RegexOptions.CultureInvariant);

            IEnumerable<string> files;
            if (fileSystem.FileExists(target))
            {
                files = [target];
            }
            else if (fileSystem.DirectoryExists(target))
            {
                files = fileSystem.EnumerateFiles(target);
            }
            else
            {
                throw new FileNotFoundException(
                    $"Path '{arguments.Path}' was not found.", target);
            }

            var matches = new List<string>();
            foreach (var file in files
                .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
                .ThenBy(file => file, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var fileMatches = new List<string>();
                var lineNumber = 0;
                var isBinary = false;
                using var stream = fileSystem.OpenRead(file);
                using var reader = new StreamReader(
                    stream, detectEncodingFromByteOrderMarks: true);
                while (await reader.ReadLineAsync(cancellationToken) is { } line)
                {
                    lineNumber++;
                    if (line.Contains('\0'))
                    {
                        isBinary = true;
                        break;
                    }
                    if (regex.IsMatch(line))
                    {
                        var displayPath = Path.GetRelativePath(root, file)
                            .Replace('\\', '/');
                        fileMatches.Add($"{displayPath}:{lineNumber}: {line}");
                    }
                }
                if (!isBinary)
                {
                    matches.AddRange(fileMatches);
                }
            }
            return string.Join(Environment.NewLine, matches);
        }
    }
}
