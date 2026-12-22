using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record AddUserFileArgs(string Data, string Filename);

    [Command("AddUserFile")]
    internal class AddUserFileCommand(
        SessionMessageManagerService _messages
        ) : CommandBase<AddUserFileArgs>
    {
        public override async Task<object?> Execute(AddUserFileArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            var message = new Message
            {
                Kind = Message.MessageKind.User,
                ContentKind = Message.MessageContentKind.File,
                Content = args.Data,
                ExtraData = args.Filename
            };
            await _messages.AppendMessageAsync(message);
            return message.Id;
        }
    }
}
