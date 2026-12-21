using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetPendingToolcalls")]
    internal class GetPendingToolcallsCommand(
        SessionMessageManagerService _messages
        ) : NoArgumentCommand
    {
        public override async Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _messages.GetPendingToolcallsAsync();
        }
    }
}
