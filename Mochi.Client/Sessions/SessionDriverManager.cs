using Microsoft.Extensions.Options;

namespace Mochi.Client.Sessions
{
    public sealed class SessionDriverManager : IAsyncDisposable
    {
        private readonly Lock _gate = new();
        private readonly HashSet<SessionDriver> _drivers = [];
        private readonly TimeSpan _inactivityTimeout;
        private readonly TimeSpan _cleanupInterval;
        private readonly TimeProvider _timeProvider;
        private readonly CancellationTokenSource _shutdown = new();
        private readonly Task _cleanupLoop;
        private bool _disposed;

        public SessionDriverManager(IOptions<SessionDriverManagerOptions> options,
            TimeProvider timeProvider)
        {
            var value = options.Value;
            if (value.InactivityTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "SessionDriverManagerOptions.InactivityTimeout must be positive.");
            }
            if (value.CleanupInterval <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "SessionDriverManagerOptions.CleanupInterval must be positive.");
            }

            _inactivityTimeout = value.InactivityTimeout;
            _cleanupInterval = value.CleanupInterval;
            _timeProvider = timeProvider;
            _cleanupLoop = CleanupLoopAsync();
        }

        /// <summary>
        /// Releases every currently idle driver whose last activity is at or before
        /// the inactivity cutoff. Returns the number of released drivers.
        /// </summary>
        public async Task<int> CleanupInactiveAsync(
            CancellationToken cancellationToken = default)
        {
            SessionDriver[] drivers;
            lock (_gate)
            {
                drivers = [.. _drivers];
            }

            var cutoff = _timeProvider.GetUtcNow() - _inactivityTimeout;
            var released = 0;
            foreach (var driver in drivers)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (await driver.TryExpireAsync(cutoff))
                {
                    released++;
                }
            }
            return released;
        }

        public async ValueTask DisposeAsync()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
            }

            await _shutdown.CancelAsync();
            await _cleanupLoop;
            _shutdown.Dispose();
        }

        internal void Track(SessionDriver driver)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _drivers.Add(driver);
            }
        }

        internal void Untrack(SessionDriver driver)
        {
            lock (_gate)
            {
                _drivers.Remove(driver);
            }
        }

        private async Task CleanupLoopAsync()
        {
            using var timer = new PeriodicTimer(_cleanupInterval, _timeProvider);
            try
            {
                while (await timer.WaitForNextTickAsync(_shutdown.Token))
                {
                    await CleanupInactiveAsync(_shutdown.Token);
                }
            }
            catch (OperationCanceledException)
                when (_shutdown.IsCancellationRequested)
            {
            }
        }
    }
}
