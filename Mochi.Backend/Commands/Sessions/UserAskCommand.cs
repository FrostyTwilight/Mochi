using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("UserAsk")]
    internal class UserAskCommand(
        SessionMessageManagerService _messages,
        ChatFrameService _frames
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            await _messages.AppendMessageAsync(new()
            {
                Kind = Protocol.Messages.Message.MessageKind.User,
                Content = args[0]
            });
            await _frames.RunFrameAsync(cancellationToken);
            return null;
        }
    }
}
