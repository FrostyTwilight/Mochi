namespace Mochi.Client.Agents
{
    public interface IToolPolicy
    {
        ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
            AgentToolCallContext context, CancellationToken cancellationToken);
    }
}
