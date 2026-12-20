using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("AddUserText")]
    internal class AddUserTextCommand(
        SessionMessageManagerService _messages
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            var msg = new Message()
            {
                Kind = Protocol.Messages.Message.MessageKind.User,
                ContentKind = Protocol.Messages.Message.MessageContentKind.Text,
                Content = args[0]
            };
            await _messages.AppendMessageAsync(msg);
            return msg.Id;
        }
    }
}
