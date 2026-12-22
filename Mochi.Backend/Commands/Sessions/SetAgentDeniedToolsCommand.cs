using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record SetAgentDeniedToolsArgs(string[] ToolNames);

    [Command("SetAgentDeniedTools", Hot = true)]
    internal class SetAgentDeniedToolsCommand(
        AgentLoopService _agent
        ) : CommandBase<SetAgentDeniedToolsArgs>
    {
        public override Task<object?> Execute(SetAgentDeniedToolsArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(
                _agent.SetDeniedTools(args.ToolNames));
        }
    }
}
