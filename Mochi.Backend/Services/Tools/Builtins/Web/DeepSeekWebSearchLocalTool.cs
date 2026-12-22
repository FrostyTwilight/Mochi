using Mochi.Backend.Abstractions;
using Mochi.Backend.Services.Tools;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins.Web
{
    internal sealed class DeepSeekWebSearchLocalTool(
        WebToolClient _web) : ToolBase<DeepSeekWebSearchLocalTool.Arguments>
    {
        public sealed record Arguments(string Query);

        public override ToolDefinition Definition { get; } = new(
            "deepseek_web_search_local",
            "Searches the web through the DeepSeek Search API and returns titles, URLs, summaries, and dates.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "query": {
                      "type": "string",
                      "description": "The search query."
                    }
                  },
                  "required": ["query"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Read: true);

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            var response = await _web.SearchWithDeepSeekAsync(
                arguments.Query, cancellationToken);
            using var document = JsonDocument.Parse(response);
            var results = document.RootElement.GetProperty("results");
            if (results.GetArrayLength() == 0)
            {
                return "No results found.";
            }

            var output = new StringBuilder();
            foreach (var result in results.EnumerateArray())
            {
                var url = result.GetProperty("url").GetString()!;
                var title = GetOptionalString(result, "title");
                var summary = GetOptionalString(result, "summary");
                var snippet = GetOptionalString(result, "snippet");
                var date = GetOptionalString(result, "date");
                var text = string.IsNullOrWhiteSpace(summary) ? snippet : summary;

                output.Append("- [")
                    .Append(string.IsNullOrWhiteSpace(title) ? url : title)
                    .Append("](").Append(url).Append(')');
                if (!string.IsNullOrWhiteSpace(text))
                {
                    output.Append(" — ")
                        .Append(string.Join(' ', text.Split(
                            (char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
                }
                if (!string.IsNullOrWhiteSpace(date))
                {
                    output.Append(" (").Append(date).Append(')');
                }
                output.AppendLine();
            }
            return output.ToString().TrimEnd();
        }

        private static string? GetOptionalString(JsonElement element, string name)
        {
            return element.TryGetProperty(name, out var value) &&
                   value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
        }
    }
}
