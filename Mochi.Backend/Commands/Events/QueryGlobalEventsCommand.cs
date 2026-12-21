using Mochi.Backend.Services;
using Mochi.Protocol.Events;

namespace Mochi.Backend.Commands.Events
{
    internal sealed record QueryGlobalEventsArgs(int Count);

    [Command("QueryGlobalEvents")]
    internal class QueryGlobalEventsCommand(
        GlobalEventService _events
        ) : CommandBase<QueryGlobalEventsArgs>
    {
        public override Task<object?> Execute(QueryGlobalEventsArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            var count = args.Count;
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
