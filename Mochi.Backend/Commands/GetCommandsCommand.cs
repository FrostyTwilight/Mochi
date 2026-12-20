using Mochi.Backend.Services;

namespace Mochi.Backend.Commands
{
    [Command("GetCommands")]
    internal class GetCommandsCommand(
        CommandExecutorService _executor
        ) : CommandBase
    {
        public override Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_executor.GetCommandNames());
        }
    }
}
