using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record DenyToolcallArgs(string[] ToolCallIds);

    [Command("DenyToolcall", Hot = true)]
    internal class DenyToolcallCommand(
        ToolcallService _tools
        ) : CommandBase<DenyToolcallArgs>
    {
        public override async Task<object?> Execute(DenyToolcallArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _tools.DenyAsync(args.ToolCallIds, cancellationToken);
        }
    }
}
