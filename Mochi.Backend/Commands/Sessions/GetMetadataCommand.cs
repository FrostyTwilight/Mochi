using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetMetadata")]
    internal class GetMetadataCommand(
        SessionManagerService _manager
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _manager.GetMetadataAsync(cancellationToken);
        }
    }
}
