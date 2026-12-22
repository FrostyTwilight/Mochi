using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("PauseAgent", Hot = true)]
    [Command("StopAgent", Hot = true)]
    internal class PauseAgentCommand(
        AgentLoopService _agent
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(_agent.RequestPause());
        }
    }
}
