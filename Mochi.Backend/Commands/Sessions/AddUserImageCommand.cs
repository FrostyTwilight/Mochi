using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record AddUserImageArgs(string Image);

    [Command("AddUserImage")]
    internal class AddUserImageCommand(
        SessionMessageManagerService _messages
        ) : CommandBase<AddUserImageArgs>
    {
        public override async Task<object?> Execute(AddUserImageArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            var msg = new Message()
            {
                Kind = Message.MessageKind.User,
                ContentKind = Message.MessageContentKind.Image,
                Content = args.Image
            };
            await _messages.AppendMessageAsync(msg);
            return msg.Id;
        }
    }
}
