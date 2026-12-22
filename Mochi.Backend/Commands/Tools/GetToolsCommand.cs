using Mochi.Backend.Commands;
using Mochi.Backend.Services.Tools;

namespace Mochi.Backend.Commands.Tools
{
    [Command("GetTools")]
    internal sealed class GetToolsCommand(
        ToolRegistry _tools) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(_tools.GetTools());
        }
    }
}
