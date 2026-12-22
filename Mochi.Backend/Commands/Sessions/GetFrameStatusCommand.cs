using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetFrameStatus")]
    internal class GetFrameStatusCommand(
        SessionManagerService _manager
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_manager.GetFrameStatus());
        }
    }
}
