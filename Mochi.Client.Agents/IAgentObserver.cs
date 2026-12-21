namespace Mochi.Client.Agents
{
    public interface IAgentObserver
    {
        ValueTask OnEventAsync(AgentEvent agentEvent);
    }
}
