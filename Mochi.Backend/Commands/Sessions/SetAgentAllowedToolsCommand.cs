using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record SetAgentAllowedToolsArgs(string[] ToolNames);

    [Command("SetAgentAllowedTools", Hot = true)]
    internal class SetAgentAllowedToolsCommand(
        AgentLoopService _agent
        ) : CommandBase<SetAgentAllowedToolsArgs>
    {
        public override Task<object?> Execute(SetAgentAllowedToolsArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(
                _agent.SetAllowedTools(args.ToolNames));
        }
    }
}
