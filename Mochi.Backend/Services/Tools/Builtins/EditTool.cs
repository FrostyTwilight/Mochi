using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal class EditTool : ToolBase<EditTool.Arguments>
    {
        private readonly bool _allowOutsideWorkspace;

        public EditTool()
            : this("edit",
                "Replaces the single occurrence of exact text in a UTF-8 file " +
                "in the session workspace.",
                "A path relative to the session workspace.", false)
        {
        }

        protected EditTool(string name, string description,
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
                    "oldText": {
                      "type": "string",
                      "description": "The exact text to replace. It must occur exactly once in the file."
                    },
                    "newText": {
                      "type": "string",
                      "description": "The replacement text. Use an empty string to delete the match."
                    }
                  },
                  "required": ["path", "oldText", "newText"],
                  "additionalProperties": false
                }
                """)!.AsObject();
            parameters["properties"]!["path"]!["description"] = pathDescription;
            Definition = new(name, description, parameters,
                Read: true, Write: true, Danger: allowOutsideWorkspace);
        }

        public sealed record Arguments(string Path, string OldText, string NewText);

        public override ToolDefinition Definition { get; }

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(arguments.OldText))
            {
                throw new ArgumentException(
                    "The text to replace must not be empty.",
                    nameof(arguments));
            }
            ArgumentNullException.ThrowIfNull(arguments.NewText);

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

            string content;
            using (var stream = context.FileSystem.OpenRead(path))
            using (var reader = new StreamReader(
                stream, detectEncodingFromByteOrderMarks: true))
            {
                content = await reader.ReadToEndAsync(cancellationToken);
            }

            var index = content.IndexOf(
                arguments.OldText, StringComparison.Ordinal);
            if (index < 0)
            {
                throw new InvalidOperationException(
                    $"Text to replace was not found in '{arguments.Path}'.");
            }
            if (content.IndexOf(
                arguments.OldText, index + arguments.OldText.Length,
                StringComparison.Ordinal) >= 0)
            {
                throw new InvalidOperationException(
                    $"Text to replace occurs more than once in " +
                    $"'{arguments.Path}'.");
            }

            var updated = string.Concat(
                content.AsSpan(0, index),
                arguments.NewText,
                content.AsSpan(index + arguments.OldText.Length));
            using (var stream = context.FileSystem.OpenWrite(path))
            using (var writer = new StreamWriter(
                stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            {
                await writer.WriteAsync(updated, cancellationToken);
            }
            return $"Edited '{arguments.Path}'.";
        }
    }
}
