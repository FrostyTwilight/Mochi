using Mochi.Protocol.Agents;

namespace Mochi.Client.Agents
{
    public interface IToolPolicy
    {
        /// <summary>
        /// Returns the backend's automatic Allow and Deny tool lists. The default
        /// derives them from AgentProfile.AllowedTools and the registered tools.
        /// </summary>
        AgentToolDefaults GetToolDefaults(AgentProfile profile,
            IReadOnlyList<string> availableTools)
        {
            var allowed = new HashSet<string>(
                profile.AllowedTools, StringComparer.Ordinal);
            return new AgentToolDefaults
            {
                Allow = [.. profile.AllowedTools],
                Deny = [.. availableTools.Where(name => !allowed.Contains(name))]
            };
        }

        /// <summary>
        /// Decides a toolcall that the backend could not handle automatically.
        /// </summary>
        ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
            AgentToolCallContext context, CancellationToken cancellationToken);
    }
}
