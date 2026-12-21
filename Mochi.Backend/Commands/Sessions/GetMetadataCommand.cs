using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetMetadata")]
    internal class GetMetadataCommand(
        SessionManagerService _manager
        ) : NoArgumentCommand
    {
        public override async Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _manager.GetMetadataAsync(cancellationToken);
        }
    }
}
