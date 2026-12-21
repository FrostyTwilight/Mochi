using Mochi.Backend.Services;
using Mochi.Protocol.Events;

namespace Mochi.Backend.Commands.Events
{
    [Command("QueryGlobalEvents")]
    internal class QueryGlobalEventsCommand(
        GlobalEventService _events
        ) : CommandBase
    {
        public override Task<object?> Execute(string[] args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var count = int.Parse(args[0]);
            var list = new List<GlobalEvent>();
            for (var i = 0; i < count; i++)
            {
                if (!_events.TryDequeue(out var ev))
                {
                    break;
                }
                list.Add(ev);
            }
            return Task.FromResult<object?>(list);
        }
    }
}
