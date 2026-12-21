using DeepSeek.Chat;
using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record QueueRunFrameArgs(
        ChatReasoningEffort Thinking = ChatReasoningEffort.Low);

    [Command("QueueRunFrame", Hot = true)]
    internal class QueueRunFrameCommand(
        ChatFrameService _frames
        ) : CommandBase<QueueRunFrameArgs>
    {
        public override async Task<object?> Execute(QueueRunFrameArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            await _frames.QueueRunFrameAsync(args.Thinking, cancellationToken);
            return null;
        }
    }
}
