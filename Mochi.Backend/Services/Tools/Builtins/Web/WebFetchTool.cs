using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins.Web
{
    internal sealed class WebFetchTool(
        WebToolClient _web) : ToolBase<WebFetchTool.Arguments>
    {
        public sealed record Arguments(string Url);

        public override ToolDefinition Definition { get; } = new(
            "webfetch",
            "Fetches a URL directly from the local machine and returns the response body.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "url": {
                      "type": "string",
                      "description": "The HTTP or HTTPS URL to fetch."
                    }
                  },
                  "required": ["url"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Read: true);

        public override Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            return _web.FetchDirectAsync(arguments.Url, cancellationToken);
        }
    }
}
