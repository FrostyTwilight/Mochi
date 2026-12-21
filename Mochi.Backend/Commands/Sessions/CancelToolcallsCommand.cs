using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("CancelToolcalls", Hot = true)]
    internal class CancelToolcallsCommand(
        ToolcallService _tools
        ) : NoArgumentCommand
    {
        public override async Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _tools.CancelPendingAsync(cancellationToken);
        }
    }
}
