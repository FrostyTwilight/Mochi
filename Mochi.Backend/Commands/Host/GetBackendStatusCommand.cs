using Mochi.Backend.Commands;
using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Host
{
    [Command("GetBackendStatus")]
    internal class GetBackendStatusCommand(
        SessionManagerService _manager
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_manager.GetStatus());
        }
    }
}
