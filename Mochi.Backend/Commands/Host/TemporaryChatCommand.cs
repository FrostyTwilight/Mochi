using DeepSeek.Chat;
using Mochi.Backend.Commands;
using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Host
{
    internal sealed record TemporaryChatArgs(
        string Prompt,
        ChatReasoningEffort Thinking = ChatReasoningEffort.Low);

    [Command("TemporaryChat", Hot = true)]
    internal class TemporaryChatCommand(
        TemporaryChatService _chat
        ) : CommandBase<TemporaryChatArgs>
    {
        public override Task<object?> Execute(TemporaryChatArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(
                _chat.Queue(args.Prompt, args.Thinking, cancellationToken));
        }
    }
}
