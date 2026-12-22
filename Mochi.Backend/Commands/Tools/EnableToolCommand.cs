using Mochi.Backend.Commands;
using Mochi.Backend.Services.Tools;

namespace Mochi.Backend.Commands.Tools
{
    internal sealed record EnableToolArgs(string[] ToolNames);

    [Command("EnableTool", Hot = true)]
    internal sealed class EnableToolCommand(
        ToolRegistry _tools) : CommandBase<EnableToolArgs>
    {
        public override Task<object?> Execute(EnableToolArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(_tools.SetEnabled(args.ToolNames, true));
        }
    }
}
