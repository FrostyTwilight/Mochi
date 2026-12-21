using Mochi.Backend.Services;

namespace Mochi.Backend.Commands
{
    [Command("GetCommands")]
    internal class GetCommandsCommand(
        CommandExecutorService _executor
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_executor.GetCommandNames());
        }
    }
}
