using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Host
{
    [Command("ProhibitHot")]
    internal class ProhibitHotCommand(
        BackendStateService _state
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<object?>(_state.ProhibitHot());
        }
    }
}
