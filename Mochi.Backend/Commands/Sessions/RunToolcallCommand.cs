using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record RunToolcallArgs(string[] ToolCallIds);

    [Command("RunToolcall", Hot = true)]
    internal class RunToolcallCommand(
        ToolcallService _tools
        ) : CommandBase<RunToolcallArgs>
    {
        public override async Task<object?> Execute(RunToolcallArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _tools.QueueRunAsync(args.ToolCallIds, cancellationToken);
        }
    }
}
