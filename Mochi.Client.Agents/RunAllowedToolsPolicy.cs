namespace Mochi.Client.Agents
{
    /// <summary>
    /// Runs every tool call that passed the agent's allowed-tool list.
    /// </summary>
    public sealed class RunAllowedToolsPolicy : IToolPolicy
    {
        public static RunAllowedToolsPolicy Instance { get; } = new();

        private RunAllowedToolsPolicy()
        {
        }

        public ValueTask<ToolDecision> DecideAsync(AgentToolCall toolCall,
            AgentToolCallContext context, CancellationToken cancellationToken)
        {
            return ValueTask.FromResult(ToolDecision.Run);
        }
    }
}
