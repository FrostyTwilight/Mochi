using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Agents;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record SetAgentToolDefaultsArgs(AgentToolDefaults Defaults);

    [Command("SetAgentToolDefaults", Hot = true)]
    [Command("SetAgentTools", Hot = true)]
    internal class SetAgentToolDefaultsCommand(
        AgentLoopService _agent
        ) : CommandBase<SetAgentToolDefaultsArgs>
    {
        public override Task<object?> Execute(SetAgentToolDefaultsArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(_agent.SetToolDefaults(args.Defaults));
        }
    }
}
