using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("UserAsk")]
    internal class UserAskCommand(
        SessionMessageManagerService _messages,
        AIChatService _chat
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            await _messages.AppendMessageAsync(new()
            {
                Kind = Protocol.Messages.Message.MessageKind.User,
                Content = args[0]
            });
            await _chat.RunFrameAsync(cancellationToken);
            return null;
        }
    }
}
