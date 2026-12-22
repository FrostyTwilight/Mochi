using Mochi.Client.Sessions;

namespace Mochi.Client.Agents
{
    public interface IAgentRunner
    {
        Task<AgentRunResult> RunAsync(AgentRunRequest request,
            SessionDriver? driver = null, CancellationToken cancellationToken = default);
    }
}
