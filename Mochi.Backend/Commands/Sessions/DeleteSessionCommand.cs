using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record DeleteSessionArgs(string SessionId);

    [Command("DeleteSession")]
    internal class DeleteSessionCommand(
        SessionManagerService _manager
        ) : CommandBase<DeleteSessionArgs>
    {
        public override async Task<object?> Execute(DeleteSessionArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            await _manager.DeleteSessionAsync(args.SessionId, cancellationToken);
            return true;
        }
    }
}
