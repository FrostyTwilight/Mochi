using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetSessionId")]
    internal class GetSessionIdCommand(
        SessionFileService _session
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err, CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_session.SessionId);
        }
    }
}
