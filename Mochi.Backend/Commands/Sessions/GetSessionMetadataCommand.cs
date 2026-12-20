using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetSessionMetadata")]
    internal class GetSessionMetadataCommand(
        SessionManagerService _manager
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _manager.GetSessionMetadataAsync(args[0], cancellationToken);
        }
    }
}
