using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("AddSystemText")]
    internal class AddSystemTextCommand(
        SessionMessageManagerService _message
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            var msg = new Message()
            {
                Content = args[0],
                Kind = Message.MessageKind.System
            };
            await _message.AppendMessageAsync(msg);
            return msg.Id;
        }
    }
}
