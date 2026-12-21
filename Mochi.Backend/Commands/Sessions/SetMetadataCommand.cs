using Mochi.Backend.Services;
using Mochi.Protocol.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record SetMetadataArgs(SessionMetadata Metadata);

    [Command("SetMetadata")]
    internal class SetMetadataCommand(
        SessionManagerService _manager
        ) : CommandBase<SetMetadataArgs>
    {
        public override async Task<object?> Execute(SetMetadataArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _manager.SetMetadataAsync(args.Metadata, cancellationToken);
        }
    }
}
