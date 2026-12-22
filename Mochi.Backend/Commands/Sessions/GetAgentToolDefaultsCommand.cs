using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetAgentToolDefaults")]
    internal class GetAgentToolDefaultsCommand(
        AgentLoopService _agent
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_agent.GetToolDefaults());
        }
    }
}
