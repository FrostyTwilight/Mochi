using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record AddAssistantTextArgs(string Text);

    [Command("AddAssistantText")]
    internal class AddAssistantTextCommand(
        SessionMessageManagerService _messages
        ) : CommandBase<AddAssistantTextArgs>
    {
        public override async Task<object?> Execute(AddAssistantTextArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            var msg = new Message()
            {
                Kind = Message.MessageKind.Assistant,
                ContentKind = Message.MessageContentKind.Text,
                Content = args.Text
            };
            await _messages.AppendMessageAsync(msg);
            return msg.Id;
        }
    }
}
