using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins.Web
{
    internal sealed class DeepSeekReadUrlLocalTool(
        WebToolClient _web) : ToolBase<DeepSeekReadUrlLocalTool.Arguments>
    {
        public sealed record Arguments(string Url);

        public override ToolDefinition Definition { get; } = new(
            "deepseek_read_url_local",
            "Fetches a URL through the DeepSeek Fetch API and returns its Markdown content.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "url": {
                      "type": "string",
                      "description": "The HTTP or HTTPS URL to read."
                    }
                  },
                  "required": ["url"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Read: true);

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            var response = await _web.FetchWithDeepSeekAsync(
                arguments.Url, cancellationToken);
            using var document = JsonDocument.Parse(response);
            return document.RootElement.GetProperty("content").GetString()
                ?? throw new JsonException(
                    "The DeepSeek Fetch API response did not contain page content.");
        }
    }
}
