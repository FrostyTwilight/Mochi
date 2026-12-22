using DeepSeek.Chat;
using Mochi.Backend.Abstractions;
using Mochi.Protocol.Backend;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools
{
    internal sealed record ToolInvocation(ITool Tool, string State);

    internal sealed class ToolRegistry
    {
        // DeepSeek executes these server-side. They share activation and discovery
        // with local tools, but are declared by type instead of as functions.
        private static readonly ServerTool[] ServerTools =
        [
            new("deepseek_web_search",
                "Lets DeepSeek search the web using its server-side web search tool."),
            new("deepseek_read_url",
                "Lets DeepSeek read links in the last user message using its server-side URL reader.")
        ];

        private readonly Dictionary<string, (ITool Tool, ToolDefinition Definition)> _builtins = [];
        private readonly ToolCatalog _catalog;
        private readonly ToolActivation _activation;

        public ToolRegistry(IEnumerable<ITool> tools, ToolCatalog catalog,
            ToolActivation activation)
        {
            _catalog = catalog;
            _activation = activation;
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
                if (ServerTools.Any(serverTool => serverTool.Name == definition.Name) ||
                    !_builtins.TryAdd(definition.Name, (tool, definition)))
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
                EnsureEnabled(name);
                return new(builtin.Tool, "");
            }

            var tool = GetConfiguredTools()
                .SingleOrDefault(item => item.Definition.Name == name);
            if (tool is null)
            {
                if (ServerTools.Any(serverTool => serverTool.Name == name))
                {
                    throw new InvalidOperationException(
                        $"Tool '{name}' is a server-side tool and cannot be run locally.");
                }
                throw new InvalidOperationException(
                    $"Tool '{name}' is not registered.");
            }
            EnsureEnabled(name);
            return new(tool.Tool, tool.Config.State);
        }

        public List<ChatTool> CreateChatTools()
        {
            var configured = GetConfiguredTools();
            var definitions = _builtins.Values
                .Select(item => item.Definition)
                .Concat(configured.Select(item => item.Definition))
                .Where(definition => _activation.IsEnabled(definition.Name))
                .OrderBy(definition => definition.Name, StringComparer.Ordinal);
            var functionTools = definitions.Select(definition => new ChatTool
            {
                Type = "function",
                Function = new()
                {
                    Name = definition.Name,
                    Description = definition.Description,
                    Parameters = definition.Parameters.DeepClone()
                }
            });
            var serverTools = ServerTools
                .Where(tool => _activation.IsEnabled(tool.Name))
                .Select(tool => new ChatTool { Type = tool.Name });
            return [.. functionTools
                .Concat(serverTools)
                .OrderBy(tool => tool.Type == "function" ? tool.Function!.Name : tool.Type,
                    StringComparer.Ordinal)];
        }

        public string[] SetEnabled(string[] names, bool enabled)
        {
            if (names.Length == 0)
            {
                throw new ArgumentException(
                    "At least one tool name is required.", nameof(names));
            }

            ValidateToolNames(names);
            _activation.SetEnabled(names, enabled);
            return names;
        }

        internal void ValidateToolNames(string[] names)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (!seen.Add(name))
                {
                    throw new InvalidOperationException(
                        $"Tool '{name}' was specified more than once.");
                }
            }

            var known = GetAllNames().ToHashSet(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (!known.Contains(name))
                {
                    throw new InvalidOperationException(
                        $"Tool '{name}' is not registered.");
                }
            }
        }

        internal void EnableValidated(string[] names)
        {
            _activation.SetEnabled(names, true);
        }

        public ToolStatus[] GetTools()
        {
            var builtins = _builtins.Values
                .Select(item => (item.Definition, State: ""));
            var configured = GetConfiguredTools()
                .Select(item => (item.Definition, item.Config.State));
            var functionTools = builtins
                .Concat(configured)
                .Select(item => new ToolStatus
                {
                    Name = item.Definition.Name,
                    Description = item.Definition.Description,
                    IsEnabled = _activation.IsEnabled(item.Definition.Name),
                    State = item.State,
                    Read = item.Definition.Read,
                    Write = item.Definition.Write,
                    Danger = item.Definition.Danger,
                    Shell = item.Definition.Shell
                });
            var serverTools = ServerTools.Select(tool => new ToolStatus
            {
                Name = tool.Name,
                Description = tool.Description,
                IsEnabled = _activation.IsEnabled(tool.Name),
                State = "",
                Read = true
            });
            return [.. functionTools
                .Concat(serverTools)
                .OrderBy(tool => tool.Name, StringComparer.Ordinal)];
        }

        private string[] GetAllNames()
        {
            return [.. _builtins.Keys
                .Concat(GetConfiguredTools().Select(item => item.Definition.Name))
                .Concat(ServerTools.Select(tool => tool.Name))
                .OrderBy(name => name, StringComparer.Ordinal)];
        }

        private void EnsureEnabled(string name)
        {
            if (!_activation.IsEnabled(name))
            {
                throw new InvalidOperationException(
                    $"Tool '{name}' is disabled.");
            }
        }

        private ConfiguredTool[] GetConfiguredTools()
        {
            var tools = _catalog.Snapshot();
            var names = new HashSet<string>(
                _builtins.Keys, StringComparer.Ordinal);
            names.UnionWith(ServerTools.Select(tool => tool.Name));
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

        private sealed record ServerTool(string Name, string Description);
    }
}
