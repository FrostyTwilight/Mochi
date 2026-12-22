using Mochi.Client.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using System.Text.Json;

namespace Mochi.Client.Agents
{
    internal static class AgentToolConfigurator
    {
        public static async Task ConfigureAsync(SessionDriver driver,
            HashSet<string> allowedTools, CancellationToken cancellationToken)
        {
            var tools = await driver.SendAsync<ToolStatus[]>(
                "GetTools", cancellationToken);
            var toDisable = tools
                .Where(tool => tool.IsEnabled && !allowedTools.Contains(tool.Name))
                .Select(tool => tool.Name)
                .ToArray();
            var toEnable = allowedTools
                .Where(name => tools.All(tool =>
                    tool.Name != name || !tool.IsEnabled))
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

            var defaults = new AgentToolDefaults
            {
                Allow = [.. allowedTools],
                Deny = tools
                    .Where(tool => !allowedTools.Contains(tool.Name))
                    .Select(tool => tool.Name)
                    .ToArray()
            };
            await driver.SendAsync<AgentToolDefaults>(
                "SetAgentToolDefaults",
                [JsonSerializer.Serialize(defaults)], cancellationToken);
        }
    }
}
