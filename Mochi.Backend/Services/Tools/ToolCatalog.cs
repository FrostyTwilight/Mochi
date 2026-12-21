using Microsoft.Extensions.Options;
using Mochi.Backend.Abstractions;
using Mochi.Protocol.Backend;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools
{
    internal sealed record ConfiguredTool(
        ToolConfig Config,
        ITool Tool,
        ToolDefinition Definition);

    internal sealed class ToolCatalog
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, LoadedAssembly> _assemblies =
            new(StringComparer.OrdinalIgnoreCase);
        private List<ToolConfig> _configs;
        private List<ConfiguredTool>? _tools;

        public ToolCatalog(IOptions<BackendConfig> options)
        {
            _configs = [.. options.Value.Tools.Select(ToolConfigNormalizer.Normalize)];
        }

        public ConfiguredTool[] Snapshot()
        {
            lock (_gate)
            {
                EnsureLoaded();
                return [.. _tools!];
            }
        }

        private void EnsureLoaded()
        {
            if (_tools is not null)
            {
                return;
            }

            var tools = new List<ConfiguredTool>();
            foreach (var config in _configs)
            {
                var assembly = GetOrLoadAssembly(config);
                tools.AddRange(CreateTools(config, assembly.Assembly));
            }
            _tools = tools;
        }

        private LoadedAssembly GetOrLoadAssembly(ToolConfig config)
        {
            if (_assemblies.TryGetValue(config.Assembly, out var loaded))
            {
                if (!string.Equals(loaded.Sha, config.Sha,
                    StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"Assembly '{config.Assembly}' is already loaded with " +
                        $"SHA-256 '{loaded.Sha}'. Restart Backend before changing it.");
                }
                return loaded;
            }

            var bytes = File.ReadAllBytes(config.Assembly);
            var sha = Convert.ToHexString(SHA256.HashData(bytes));
            if (!string.Equals(sha, config.Sha, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"Assembly '{config.Assembly}' has SHA-256 '{sha}', " +
                    $"not '{config.Sha}'.");
            }
            var result = new LoadedAssembly(
                sha, Assembly.LoadFrom(config.Assembly));
            _assemblies.Add(config.Assembly, result);
            return result;
        }

        private static List<ConfiguredTool> CreateTools(
            ToolConfig config, Assembly assembly)
        {
            var types = GetToolTypes(assembly);
            if (types.Count == 0)
            {
                throw new InvalidOperationException(
                    $"Assembly '{assembly.Location}' contains no ITool types.");
            }
            return [.. types.Select(type =>
            {
                var tool = (ITool)(Activator.CreateInstance(type)
                    ?? throw new InvalidOperationException(
                        $"Could not create tool type '{type.FullName}'."));
                var definition = tool.Definition;
                if (string.IsNullOrWhiteSpace(definition.Name))
                {
                    throw new InvalidOperationException(
                        $"Tool '{type.FullName}' has an empty name.");
                }
                return new ConfiguredTool(
                    config,
                    tool,
                    definition with
                    {
                        Parameters = (JsonObject)definition.Parameters.DeepClone()
                    });
            })];
        }

        private static List<Type> GetToolTypes(Assembly assembly)
        {
            return [.. assembly.GetTypes()
                .Where(IsToolType)
                .OrderBy(type => type.FullName, StringComparer.Ordinal)];
        }

        private static bool IsToolType(Type type)
        {
            return type is { IsClass: true, IsAbstract: false } &&
                   typeof(ITool).IsAssignableFrom(type);
        }

        private sealed record LoadedAssembly(
            string Sha,
            Assembly Assembly);
    }
}
