using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record AddToolcallResultMessageArgs(string ToolCallId, string Content);

    [Command("AddToolcallResultMessage", Hot = true)]
    internal class AddToolcallResultMessageCommand(
        ToolcallService _tools
        ) : CommandBase<AddToolcallResultMessageArgs>
    {
        public override async Task<object?> Execute(
            AddToolcallResultMessageArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _tools.AddResultMessageAsync(
                args.ToolCallId, args.Content, cancellationToken);
        }
    }
}
