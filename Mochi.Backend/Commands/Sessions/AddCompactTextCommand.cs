using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("AddCompactText")]
    internal class AddCompactTextCommand(
        SessionMessageManagerService _message
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var msg = new Message()
            {
                Content = args[0],
                Kind = Message.MessageKind.Compact,
                ContentKind = Message.MessageContentKind.Text
            };
            await _message.AppendMessageAsync(msg);
            return msg.Id;
        }
    }
}
