using Mochi.Protocol.Events;
using System.Threading.Channels;

namespace Mochi.Client.Sessions
{
    /// <summary>
    /// The single owner allowed to send commands for a session and receive its events.
    /// Disposing the driver releases that role but leaves the backend bound to the session.
    /// </summary>
    public sealed class SessionDriver : IAsyncDisposable
    {
        private readonly Lock _gate = new();
        private readonly BackendController _controller;
        private readonly SessionRuntime _runtime;
        private readonly SessionDriverManager _manager;
        private readonly TimeProvider _timeProvider;
        private readonly Channel<GlobalEvent> _events =
            Channel.CreateUnbounded<GlobalEvent>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = true,
                AllowSynchronousContinuations = false
            });
        private bool _accepting = true;
        private bool _runActive;
        private int _activeSends;
        private long _lastActivityTicks;
        private TaskCompletionSource? _sendsDrained;
        private Task? _disposeTask;

        internal SessionDriver(BackendController controller, SessionRuntime runtime,
            SessionDriverManager manager, TimeProvider timeProvider, string sessionId)
        {
            _controller = controller;
            _runtime = runtime;
            _manager = manager;
            _timeProvider = timeProvider;
            _lastActivityTicks = timeProvider.GetUtcNow().UtcTicks;
            SessionId = sessionId;
            manager.Track(this);
        }

        public string SessionId { get; }

        public DateTimeOffset LastActivityAt =>
            new(Volatile.Read(ref _lastActivityTicks), TimeSpan.Zero);

        public ChannelReader<GlobalEvent> Events => _events.Reader;

        public Task<T> SendAsync<T>(string command,
            CancellationToken cancellationToken = default)
        {
            return SendAsync<T>(command, [], cancellationToken);
        }

        public async Task<T> SendAsync<T>(string command, string[] args,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_accepting)
                {
                    throw new InvalidOperationException(
                        "The session driver is no longer active.");
                }
                _activeSends++;
            }
            Touch();

            try
            {
                return await _controller.SendAsync<T>(
                    command, args, cancellationToken);
            }
            finally
            {
                lock (_gate)
                {
                    _activeSends--;
                    if (_activeSends == 0)
                    {
                        _sendsDrained?.TrySetResult();
                    }
                }
                Touch();
            }
        }

        public ValueTask DisposeAsync()
        {
            Task task;
            lock (_gate)
            {
                if (_disposeTask is null)
                {
                    _accepting = false;
                    _disposeTask = _activeSends == 0
                        ? Release()
                        : WaitAndReleaseAsync(
                            (_sendsDrained ??=
                                new TaskCompletionSource(
                                    TaskCreationOptions.RunContinuationsAsynchronously))
                            .Task);
                }
                task = _disposeTask;
            }

            return new ValueTask(task);
        }

        /// <summary>
        /// Stops the backend serving this session, even while the driver is still active.
        /// Other drivers cannot be stopped through this driver.
        /// </summary>
        public Task StopBackendAsync(CancellationToken cancellationToken = default)
        {
            return _runtime.StopSessionAsync(this, cancellationToken);
        }

        internal void Publish(GlobalEvent ev)
        {
            Touch();
            _events.Writer.TryWrite(ev);
        }

        internal bool TryBeginRun()
        {
            lock (_gate)
            {
                if (!_accepting || _runActive)
                {
                    return false;
                }
                _runActive = true;
                Touch();
                return true;
            }
        }

        internal void EndRun()
        {
            lock (_gate)
            {
                _runActive = false;
            }
            Touch();
        }

        internal async ValueTask<bool> TryExpireAsync(DateTimeOffset cutoff)
        {
            lock (_gate)
            {
                if (!_accepting || _runActive || _activeSends != 0 ||
                    LastActivityAt > cutoff)
                {
                    return false;
                }
                _accepting = false;
            }

            await DisposeAsync();
            return true;
        }

        internal void Invalidate(Exception? error = null)
        {
            lock (_gate)
            {
                _accepting = false;
            }
            _manager.Untrack(this);
            _events.Writer.TryComplete(error);
        }

        private Task Release()
        {
            _runtime.ReleaseDriver(this);
            _manager.Untrack(this);
            _events.Writer.TryComplete();
            return Task.CompletedTask;
        }

        private async Task WaitAndReleaseAsync(Task sendsDrained)
        {
            await sendsDrained;
            await Release();
        }

        private void Touch()
        {
            Interlocked.Exchange(ref _lastActivityTicks,
                _timeProvider.GetUtcNow().UtcTicks);
        }
    }
}
