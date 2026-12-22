using Mochi.Backend.Commands;
using Mochi.Backend.Services.Tools;

namespace Mochi.Backend.Commands.Tools
{
    internal sealed record DisableToolArgs(string[] ToolNames);

    [Command("DisableTool", Hot = true)]
    internal sealed class DisableToolCommand(
        ToolRegistry _tools) : CommandBase<DisableToolArgs>
    {
        public override Task<object?> Execute(DisableToolArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(_tools.SetEnabled(args.ToolNames, false));
        }
    }
}
