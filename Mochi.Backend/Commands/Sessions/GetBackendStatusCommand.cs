using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetBackendStatus")]
    internal class GetBackendStatusCommand(
        SessionManagerService _manager
        ) : CommandBase
    {
        public override Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_manager.GetStatus());
        }
    }
}
