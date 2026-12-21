using Mochi.Protocol.Events;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace Mochi.Backend.Services
{
    internal sealed class GlobalEventService
    {
        private readonly ConcurrentQueue<GlobalEvent> _events = [];

        public void Publish(GlobalEvent ev)
        {
            _events.Enqueue(ev);
        }

        public bool TryDequeue([NotNullWhen(true)] out GlobalEvent? ev)
        {
            return _events.TryDequeue(out ev);
        }

        public void Clear()
        {
            _events.Clear();
        }
    }
}
