namespace Mochi.Client.Agents
{
    public interface IAgentRunner
    {
        Task<AgentRunResult> RunAsync(AgentRunRequest request,
            CancellationToken cancellationToken = default);
    }
}
