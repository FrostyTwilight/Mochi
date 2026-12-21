using DeepSeek.Chat;
using Mochi.Backend.Abstractions;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools
{
    internal sealed record ToolInvocation(ITool Tool, string State);

    internal sealed class ToolRegistry
    {
        private readonly Dictionary<string, (ITool Tool, ToolDefinition Definition)> _builtins = [];
        private readonly ToolCatalog _catalog;

        public ToolRegistry(IEnumerable<ITool> tools, ToolCatalog catalog)
        {
            _catalog = catalog;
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
                if (!_builtins.TryAdd(definition.Name, (tool, definition)))
                {
                    throw new InvalidOperationException(
                        $"Tool '{definition.Name}' was registered more than once.");
                }
            }
        }

        public ToolInvocation Get(string name)
        {
            if (_builtins.TryGetValue(name, out var builtin))
            {
                return new(builtin.Tool, "");
            }

            var tool = GetConfiguredTools()
                .SingleOrDefault(item => item.Definition.Name == name);
            return tool is null
                ? throw new InvalidOperationException(
                    $"Tool '{name}' is not registered.")
                : new(tool.Tool, tool.Config.State);
        }

        public List<ChatTool> CreateChatTools()
        {
            var definitions = _builtins.Values
                .Select(item => item.Definition)
                .Concat(GetConfiguredTools().Select(item => item.Definition))
                .OrderBy(definition => definition.Name, StringComparer.Ordinal);
            return [.. definitions.Select(definition => new ChatTool
            {
                Type = "function",
                Function = new()
                {
                    Name = definition.Name,
                    Description = definition.Description,
                    Parameters = definition.Parameters.DeepClone()
                }
            })];
        }

        private ConfiguredTool[] GetConfiguredTools()
        {
            var tools = _catalog.Snapshot();
            var names = new HashSet<string>(
                _builtins.Keys, StringComparer.Ordinal);
            foreach (var tool in tools)
            {
                if (!names.Add(tool.Definition.Name))
                {
                    throw new InvalidOperationException(
                        $"Tool '{tool.Definition.Name}' is registered more than once.");
                }
            }
            return tools;
        }
    }
}
