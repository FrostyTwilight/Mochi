using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record AddSystemTextArgs(string Text);

    [Command("AddSystemText")]
    internal class AddSystemTextCommand(
        SessionMessageManagerService _message
        ) : CommandBase<AddSystemTextArgs>
    {
        public override async Task<object?> Execute(AddSystemTextArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            var msg = new Message()
            {
                Content = args.Text,
                Kind = Message.MessageKind.System
            };
            await _message.AppendMessageAsync(msg);
            return msg.Id;
        }
    }
}
