using Mochi.Backend.Services;

namespace Mochi.Backend.Commands
{
    [Command("TemporaryChat")]
    internal class TemporaryChatCommand(
        TemporaryChatService _chat
        ) : CommandBase
    {
        public override Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var thinking = ThinkingLevel.Parse(args.Length > 1 ? args[1] : null);
            return Task.FromResult<object?>(
                _chat.Queue(args[0], thinking, cancellationToken));
        }
    }
}
