using Mochi.Protocol.Events;
using System.Diagnostics.CodeAnalysis;

namespace Mochi.Backend.Services
{
    internal sealed class GlobalEventService
    {
        private readonly object _gate = new();
        private readonly BackendOutputService _output;
        private readonly Queue<GlobalEvent> _events = [];

        public GlobalEventService(BackendOutputService output)
        {
            _output = output;
        }

        public void Publish(GlobalEvent ev)
        {
            lock (_gate)
            {
                if (_output.TryPushEvent(ev))
                {
                    return;
                }
                _events.Enqueue(ev);
            }
        }

        public bool TryDequeue([NotNullWhen(true)] out GlobalEvent? ev)
        {
            lock (_gate)
            {
                return _events.TryDequeue(out ev);
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _events.Clear();
            }
        }

        public void SetHumanReadable(bool humanReadable)
        {
            lock (_gate)
            {
                _output.SetHumanReadable(humanReadable);
                if (humanReadable)
                {
                    return;
                }

                while (_events.TryDequeue(out var ev))
                {
                    if (!_output.TryPushEvent(ev))
                    {
                        _events.Enqueue(ev);
                        break;
                    }
                }
            }
        }
    }
}
