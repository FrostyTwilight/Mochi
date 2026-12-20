using Mochi.Backend.Services;

namespace Mochi.Backend.Commands
{
    [Command("TemporaryChat")]
    internal class TemporaryChatCommand(
        TemporaryChatService _chat
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _chat.CompleteAsync(args[0], cancellationToken);
        }
    }
}
