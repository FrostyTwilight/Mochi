using Mochi.Client.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using System.Text.Json;

namespace Mochi.Client.Agents
{
    internal static class AgentToolConfigurator
    {
        public static async Task ConfigureAsync(SessionDriver driver,
            AgentRunRequest request, CancellationToken cancellationToken)
        {
            var tools = await driver.SendAsync<ToolStatus[]>(
                "GetTools", cancellationToken);
            var defaults = request.ToolPolicy?.GetToolDefaults(
                    request.Profile,
                    tools.Select(tool => tool.Name).ToArray())
                ?? new AgentToolDefaults();
            var denied = new HashSet<string>(
                defaults.Deny, StringComparer.Ordinal);
            var enabled = (request.ToolPolicy?.GetEnabledTools(
                    request.Profile,
                    tools.Select(tool => tool.Name).ToArray()) ?? [])
                .Where(name => !denied.Contains(name))
                .ToHashSet(StringComparer.Ordinal);
            var toDisable = tools
                .Where(tool => tool.IsEnabled && !enabled.Contains(tool.Name))
                .Select(tool => tool.Name)
                .ToArray();
            var toEnable = enabled
                .Where(name => tools.Any(tool => tool.Name == name && !tool.IsEnabled))
                .ToArray();
            if (toDisable.Length != 0)
            {
                await driver.SendAsync<string[]>(
                    "DisableTool", toDisable, cancellationToken);
            }
            if (toEnable.Length != 0)
            {
                await driver.SendAsync<string[]>(
                    "EnableTool", toEnable, cancellationToken);
            }

            await driver.SendAsync<AgentToolDefaults>(
                "SetAgentToolDefaults",
                [JsonSerializer.Serialize(defaults)], cancellationToken);
        }
    }
}
