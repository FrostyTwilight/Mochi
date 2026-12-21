using DeepSeek.Chat;
using Mochi.Backend.Abstractions;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools
{
    internal sealed class ToolRegistry
    {
        private readonly Dictionary<string, (ITool Tool, ToolDefinition Definition)> _tools = [];

        public ToolRegistry(IEnumerable<ITool> tools)
        {
            foreach (var tool in tools)
            {
                var definition = tool.Definition with
                {
                    Parameters = (JsonObject)tool.Definition.Parameters.DeepClone()
                };
                if (string.IsNullOrWhiteSpace(definition.Name))
                {
                    throw new InvalidOperationException(
                        "A tool must have a non-empty name.");
                }
                if (!_tools.TryAdd(definition.Name, (tool, definition)))
                {
                    throw new InvalidOperationException(
                        $"Tool '{definition.Name}' was registered more than once.");
                }
            }
        }

        public ITool Get(string name)
        {
            return _tools.TryGetValue(name, out var registration)
                ? registration.Tool
                : throw new InvalidOperationException(
                    $"Tool '{name}' is not registered.");
        }

        public List<ChatTool> CreateChatTools()
        {
            return [.. _tools.Values
                .OrderBy(registration => registration.Definition.Name, StringComparer.Ordinal)
                .Select(registration => new ChatTool
                {
                    Type = "function",
                    Function = new()
                    {
                        Name = registration.Definition.Name,
                        Description = registration.Definition.Description,
                        Parameters = registration.Definition.Parameters.DeepClone()
                    }
                })];
        }
    }
}
