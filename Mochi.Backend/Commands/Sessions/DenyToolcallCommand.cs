using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("DenyToolcall")]
    internal class DenyToolcallCommand(
        ToolcallService _tools
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _tools.DenyAsync(args[0], cancellationToken);
        }
    }
}
