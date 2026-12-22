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
            var approval = new HashSet<string>(
                GetApprovalTools(profile, availableTools), StringComparer.Ordinal);
            return new AgentToolDefaults
            {
                Allow = [.. profile.AllowedTools],
                Deny = [.. availableTools.Where(name =>
                    !allowed.Contains(name) && !approval.Contains(name))]
            };
        }

        /// <summary>
        /// Returns tools that are enabled for the model but whose calls are not
        /// handled by the backend. Each call is passed to <see cref="DecideAsync"/>.
        /// </summary>
        IReadOnlyList<string> GetApprovalTools(AgentProfile profile,
            IReadOnlyList<string> availableTools)
        {
            return [];
        }

        /// <summary>
        /// Returns the tools sent to the model. Calls to enabled tools that are not in
        /// the automatic Allow or Deny lists are passed to <see cref="DecideAsync"/>.
        /// </summary>
        IReadOnlyList<string> GetEnabledTools(AgentProfile profile,
            IReadOnlyList<string> availableTools)
        {
            var defaults = GetToolDefaults(profile, availableTools);
            return [.. defaults.Allow
                .Concat(GetApprovalTools(profile, availableTools))
                .Distinct(StringComparer.Ordinal)];
        }

        /// <summary>
        /// Decides a toolcall that the backend could not handle automatically.
        /// </summary>
        ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
            AgentToolCallContext context, CancellationToken cancellationToken);
    }
}
