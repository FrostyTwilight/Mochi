using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal sealed class EchoTool : ToolBase<EchoTool.Arguments>
    {
        public sealed record Arguments(string Text);

        public override ToolDefinition Definition { get; } = new(
            "echo",
            "Returns the provided text unchanged.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "text": {
                      "type": "string",
                      "description": "The text to return."
                    }
                  },
                  "required": ["text"],
                  "additionalProperties": false
                }
                """)!.AsObject());

        public override Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(arguments.Text);
        }
    }
}
