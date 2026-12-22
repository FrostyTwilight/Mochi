using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record UserInterjectArgs(string Text);

    [Command("UserInterject")]
    [Command("InterjectUser")]
    internal class UserInterjectCommand(
        SessionMessageManagerService _messages
        ) : CommandBase<UserInterjectArgs>
    {
        public override async Task<object?> Execute(UserInterjectArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = new Message
            {
                Kind = Message.MessageKind.User,
                ContentKind = Message.MessageContentKind.Text,
                Content = args.Text
            };
            await _messages.AppendMessageAsync(message);
            return message.Id;
        }
    }
}
