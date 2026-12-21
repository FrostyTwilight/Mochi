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

        public ToolCatalog(IOptions<MochiConfig> options)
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
            return [.. ResolveToolTypes(assembly, config.FullName).Select(type =>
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

        private static List<Type> ResolveToolTypes(
            Assembly assembly, string fullName)
        {
            if (fullName == "*")
            {
                return GetToolTypes(assembly);
            }

            var exact = assembly.GetType(fullName, throwOnError: false);
            if (exact is not null)
            {
                if (!IsToolType(exact))
                {
                    throw new InvalidOperationException(
                        $"Type '{fullName}' does not implement ITool.");
                }
                return [exact];
            }

            var prefix = fullName.TrimEnd('.') + ".";
            var matches = GetToolTypes(assembly)
                .Where(type => type.FullName!.StartsWith(
                    prefix, StringComparison.Ordinal))
                .ToList();
            if (matches.Count == 0)
            {
                throw new InvalidOperationException(
                    $"No tool type or namespace matching '{fullName}' was " +
                    $"found in assembly '{assembly.Location}'.");
            }
            return matches;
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
