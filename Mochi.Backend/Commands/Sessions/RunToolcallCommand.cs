using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("RunToolcall")]
    internal class RunToolcallCommand(
        ToolcallService _tools
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _tools.RunAsync(args[0], cancellationToken);
        }
    }
}
