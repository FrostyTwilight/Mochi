using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record ForkSessionArgs(long? MessageId = null);

    [Command("ForkSession")]
    internal class ForkSessionCommand(
        SessionManagerService _manager
        ) : CommandBase<ForkSessionArgs>
    {
        public override async Task<object?> Execute(ForkSessionArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _manager.ForkSessionAsync(args.MessageId, cancellationToken);
        }
    }
}
