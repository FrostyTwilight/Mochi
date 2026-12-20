using Mochi.Backend.Services;
using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("SetMetadata")]
    internal class SetMetadataCommand(
        SessionManagerService _manager
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var metadata = JsonSerializer.Deserialize<SessionMetadata>(args[0])!;
            return await _manager.SetMetadataAsync(metadata, cancellationToken);
        }
    }
}
