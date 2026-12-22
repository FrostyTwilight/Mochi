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
        private readonly Action _touchBackend;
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
        private TaskCompletionSource? _sendsDrained;
        private readonly TaskCompletionSource _released =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Task? _disposeTask;

        internal SessionDriver(BackendController controller, SessionRuntime runtime,
            Action touchBackend, string? sessionId)
        {
            _controller = controller;
            _runtime = runtime;
            _touchBackend = touchBackend;
            SessionId = sessionId;
        }

        /// <summary>
        /// Null for a backend driver leased by <see cref="SessionRuntime.OpenColdBackend"/>.
        /// </summary>
        public string? SessionId { get; }

        public ChannelReader<GlobalEvent> Events => _events.Reader;

        public Task<T> SendAsync<T>(string command,
            CancellationToken cancellationToken = default)
        {
            return SendAsync<T>(command, [], cancellationToken);
        }

        /// <summary>
        /// Stops the agent before its next model frame. Pending tool calls are handled
        /// first; the current frame is not interrupted.
        /// </summary>
        public Task<bool> PauseAgentAsync(
            CancellationToken cancellationToken = default)
        {
            return SendAsync<bool>("PauseAgent", cancellationToken);
        }

        /// <summary>
        /// Stops the current chat frame without stopping the backend process.
        /// </summary>
        public Task StopFrameAsync(
            CancellationToken cancellationToken = default)
        {
            return SendAsync<object?>("StopFrame", cancellationToken);
        }

        public async Task<T> SendAsync<T>(string command, string[] args,
            CancellationToken cancellationToken = default)
        {
            if (command.Equals("ProhibitHot", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    "ProhibitHot is controlled by SessionRuntime. " +
                    "Use OpenColdBackend to obtain a disallow-hot backend.");
            }
            lock (_gate)
            {
                if (!_accepting)
                {
                    throw new InvalidOperationException(
                        "The session driver is no longer active.");
                }
                _activeSends++;
            }
            _touchBackend();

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
                _touchBackend();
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
                        ? ReleaseAsync()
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

        /// <summary>
        /// Stops the backend immediately, even while commands are in flight.
        /// The driver is invalidated and cannot be used again.
        /// </summary>
        public Task ForceStopBackendAsync(CancellationToken cancellationToken = default)
        {
            return _runtime.ForceStopSessionAsync(this, cancellationToken);
        }

        internal void Publish(GlobalEvent ev)
        {
            _touchBackend();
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
                _touchBackend();
                return true;
            }
        }

        internal bool IsIdle
        {
            get
            {
                lock (_gate)
                {
                    return _accepting && !_runActive && _activeSends == 0;
                }
            }
        }

        internal void EndRun()
        {
            lock (_gate)
            {
                _runActive = false;
            }
            _touchBackend();
        }

        internal void Invalidate(Exception? error = null)
        {
            lock (_gate)
            {
                _accepting = false;
            }
            _events.Writer.TryComplete(error);
            _released.TrySetResult();
        }

        internal Task WaitForReleaseAsync(CancellationToken cancellationToken)
        {
            return _released.Task.WaitAsync(cancellationToken);
        }

        private async Task ReleaseAsync()
        {
            _runtime.ReleaseDriver(this);
            _events.Writer.TryComplete();
            _released.TrySetResult();
            await _runtime.TrimColdBackendsAsync();
        }

        private async Task WaitAndReleaseAsync(Task sendsDrained)
        {
            await sendsDrained;
            await ReleaseAsync();
        }
    }
}
