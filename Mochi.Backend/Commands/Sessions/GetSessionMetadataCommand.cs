using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record GetSessionMetadataArgs(string SessionId);

    [Command("GetSessionMetadata")]
    internal class GetSessionMetadataCommand(
        SessionManagerService _manager
        ) : CommandBase<GetSessionMetadataArgs>
    {
        public override async Task<object?> Execute(GetSessionMetadataArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _manager.GetSessionMetadataAsync(args.SessionId, cancellationToken);
        }
    }
}
