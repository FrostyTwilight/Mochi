using Mochi.Client.Agents;

namespace Mochi.Frontend.Services;

/// <summary>
/// The AgentProfile allow list is the complete automatic policy. Any tool call
/// that still needs a client decision is denied rather than silently executed.
/// </summary>
public sealed class DenyUnlistedToolPolicy : IToolPolicy
{
    public static DenyUnlistedToolPolicy Instance { get; } = new();

    private DenyUnlistedToolPolicy()
    {
    }

    public ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
        AgentToolCallContext context, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ToolDecision.Deny);
}
