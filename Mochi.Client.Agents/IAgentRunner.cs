using Mochi.Client.Sessions;

namespace Mochi.Client.Agents
{
    public interface IAgentRunner
    {
        Task<AgentRunResult> RunAsync(AgentRunRequest request,
            CancellationToken cancellationToken = default);
        Task<AgentRunResult> RunAsync(AgentRunRequest request,
            SessionDriver driver, CancellationToken cancellationToken = default);
    }
}
