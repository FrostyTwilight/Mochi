using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record AddCompactTextArgs(string Text);

    [Command("AddCompactText")]
    internal class AddCompactTextCommand(
        SessionMessageManagerService _message
        ) : CommandBase<AddCompactTextArgs>
    {
        public override async Task<object?> Execute(AddCompactTextArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var msg = new Message()
            {
                Content = args.Text,
                Kind = Message.MessageKind.Compact,
                ContentKind = Message.MessageContentKind.Text
            };
            await _message.AppendMessageAsync(msg);
            return msg.Id;
        }
    }
}
