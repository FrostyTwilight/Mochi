using DeepSeek.Chat;
using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record UserAskArgs(string Prompt);

    [Command("UserAsk", Hot = true)]
    internal class UserAskCommand(
        SessionMessageManagerService _messages,
        ChatFrameService _frames,
        SessionMetadataService _metadata
        ) : CommandBase<UserAskArgs>
    {
        public override async Task<object?> Execute(UserAskArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            _frames.EnsureCanRunFrame();
            await _metadata.EnsureValidAsync(cancellationToken);
            await _messages.AppendMessageAsync(new()
            {
                Kind = Protocol.Messages.Message.MessageKind.User,
                Content = args.Prompt
            });
            await _frames.QueueRunFrameAsync(ChatReasoningEffort.Low, cancellationToken);
            return null;
        }
    }
}
