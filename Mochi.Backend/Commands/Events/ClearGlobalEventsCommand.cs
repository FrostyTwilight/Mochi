using Mochi.Backend.Services;

namespace Mochi.Backend.Commands.Events
{
    [Command("ClearGlobalEvents")]
    internal class ClearGlobalEventsCommand(
        GlobalEventService _events
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err,
            CancellationToken cancellationToken)
        {
            _events.Clear();
            return Task.FromResult<object?>(null);
        }
    }
}
