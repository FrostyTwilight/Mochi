namespace Mochi.Client.Agents
{
    public interface IToolPolicy
    {
        /// <summary>
        /// Decides a toolcall that the backend could not handle automatically.
        /// </summary>
        ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
            AgentToolCallContext context, CancellationToken cancellationToken);
    }
}
