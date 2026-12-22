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
            var allowed = defaults.Allow
                .Where(name => !denied.Contains(name))
                .ToHashSet(StringComparer.Ordinal);
            var toDisable = tools
                .Where(tool => tool.IsEnabled && !allowed.Contains(tool.Name))
                .Select(tool => tool.Name)
                .ToArray();
            var toEnable = defaults.Allow
                .Where(name => !denied.Contains(name) &&
                    tools.All(tool => tool.Name != name || !tool.IsEnabled))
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
