using Mochi.Protocol.Events;

namespace Mochi.Backend.Services
{
    internal sealed class GlobalEventService(BackendOutputService _output)
    {
        private readonly Lock _gate = new();
        private readonly List<Action<GlobalEvent>> _subscribers = [];

        public IDisposable Subscribe(Action<GlobalEvent> subscriber)
        {
            ArgumentNullException.ThrowIfNull(subscriber);
            lock (_gate)
            {
                _subscribers.Add(subscriber);
            }
            return new Subscription(this, subscriber);
        }

        public void Publish(GlobalEvent ev)
        {
            _output.WriteEvent(ev);
            Action<GlobalEvent>[] subscribers;
            lock (_gate)
            {
                subscribers = [.. _subscribers];
            }
            foreach (var subscriber in subscribers)
            {
                subscriber(ev);
            }
        }

        private void Unsubscribe(Action<GlobalEvent> subscriber)
        {
            lock (_gate)
            {
                _subscribers.Remove(subscriber);
            }
        }

        private sealed class Subscription(
            GlobalEventService owner,
            Action<GlobalEvent> subscriber) : IDisposable
        {
            private bool _disposed;

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                owner.Unsubscribe(subscriber);
            }
        }
    }
}
