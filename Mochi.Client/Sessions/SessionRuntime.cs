using Microsoft.Extensions.Options;

namespace Mochi.Client.Sessions
{
    /// <summary>
    /// Orchestrates backend allocation for sessions. The live backends, bindings,
    /// event pumps and cleanup state are owned by <see cref="SessionBackendPool"/>.
    /// </summary>
    public sealed class SessionRuntime : ISessionRuntime
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly SessionBackendPool _pool;
        private readonly BackendProfile? _defaultProfile;
        private readonly TimeProvider _timeProvider;
        private readonly TimeSpan _backendInactivityTimeout;
        private readonly TimeSpan _backendCleanupInterval;
        private readonly int _maxHotBackends;
        private readonly CancellationTokenSource _backendCleanupShutdown = new();
        private readonly Task _backendCleanupLoop;
        private bool _disposed;

        public SessionRuntime(IOptions<SessionRuntimeOptions> options,
            IBackendFactory backendFactory,
            TimeProvider timeProvider)
        {
            var value = options.Value;
            if (value.BackendInactivityTimeout <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "SessionRuntimeOptions.BackendInactivityTimeout must be positive.");
            }
            if (value.BackendCleanupInterval <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "SessionRuntimeOptions.BackendCleanupInterval must be positive.");
            }
            if (value.MaxHotBackends <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(options),
                    "SessionRuntimeOptions.MaxHotBackends must be positive.");
            }

            _defaultProfile = value.DefaultProfile;
            _timeProvider = timeProvider;
            _backendInactivityTimeout = value.BackendInactivityTimeout;
            _backendCleanupInterval = value.BackendCleanupInterval;
            _maxHotBackends = value.MaxHotBackends;
            _pool = new SessionBackendPool(backendFactory, timeProvider);
            _backendCleanupLoop = CleanupInactiveBackendsLoopAsync();
        }

        public async Task<SessionDriver> OpenSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            return (await OpenSessionCoreAsync(
                sessionId, null, Timeout.InfiniteTimeSpan, cancellationToken))!;
        }

        public async Task<SessionDriver> OpenSessionAsync(string sessionId,
            BackendProfile profile, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(profile);
            return (await OpenSessionCoreAsync(
                sessionId, profile, Timeout.InfiniteTimeSpan, cancellationToken))!;
        }

        public Task<SessionDriver?> TryOpenSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            return OpenSessionCoreAsync(
                sessionId, null, TimeSpan.Zero, cancellationToken);
        }

        public Task<SessionDriver?> TryOpenSessionAsync(string sessionId,
            TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            ValidateTimeout(timeout);
            return OpenSessionCoreAsync(
                sessionId, null, timeout, cancellationToken);
        }

        public Task<SessionDriver?> TryOpenSessionAsync(string sessionId,
            BackendProfile profile, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(profile);
            return OpenSessionCoreAsync(
                sessionId, profile, TimeSpan.Zero, cancellationToken);
        }

        public Task<SessionDriver?> TryOpenSessionAsync(string sessionId,
            BackendProfile profile, TimeSpan timeout,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(profile);
            ValidateTimeout(timeout);
            return OpenSessionCoreAsync(
                sessionId, profile, timeout, cancellationToken);
        }

        public Task<SessionDriver> CreateSessionAsync(
            CancellationToken cancellationToken = default)
        {
            return CreateSessionCoreAsync(null, cancellationToken);
        }

        public Task<SessionDriver> CreateSessionAsync(BackendProfile profile,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(profile);
            return CreateSessionCoreAsync(profile, cancellationToken);
        }

        public async Task<SessionDriver> OpenColdBackend(
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var targetProfile = _defaultProfile
                    ?? throw new InvalidOperationException(
                        "No default backend profile is configured.");
                var profileKey = SessionIdentity.GetProfileKey(targetProfile);
                await _pool.WaitForPendingCleanupsAsync(cancellationToken);
                var entry = await _pool.FindColdBackendAsync(
                    profileKey, disallowHot: true, cancellationToken);
                if (entry is null)
                {
                    entry = await _pool.StartBackendAsync(
                        targetProfile, profileKey, disallowHot: true,
                        cancellationToken);
                }
                return _pool.BindUnboundDriver(entry, this);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task StopSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            await StopSessionCoreAsync(
                sessionId, Timeout.InfiniteTimeSpan, cancellationToken);
        }

        public Task<bool> TryStopSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            return StopSessionCoreAsync(
                sessionId, TimeSpan.Zero, cancellationToken);
        }

        public Task<bool> TryStopSessionAsync(string sessionId,
            TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            ValidateTimeout(timeout);
            return StopSessionCoreAsync(
                sessionId, timeout, cancellationToken);
        }

        public async Task ForceStopSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            var normalizedSessionId =
                SessionIdentity.NormalizeSessionId(sessionId);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                await _pool.ForceStopSessionAsync(
                    normalizedSessionId, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<bool> StopSessionCoreAsync(string sessionId,
            TimeSpan waitTimeout, CancellationToken cancellationToken)
        {
            var normalizedSessionId =
                SessionIdentity.NormalizeSessionId(sessionId);
            var deadline = GetDeadline(waitTimeout);
            while (true)
            {
                SessionDriver? driverToWait = null;
                await _gate.WaitAsync(cancellationToken);
                try
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    var bound = _pool.GetBinding(normalizedSessionId);
                    if (bound is not null && !bound.Controller.IsRunning)
                    {
                        await _pool.DiscardEntryAsync(bound);
                        bound = null;
                    }

                    if (bound?.Driver is not null)
                    {
                        if (waitTimeout == TimeSpan.Zero)
                        {
                            return false;
                        }
                        driverToWait = bound.Driver;
                    }
                    else
                    {
                        await _pool.StopSessionAsync(
                            normalizedSessionId, cancellationToken);
                        return true;
                    }
                }
                finally
                {
                    _gate.Release();
                }

                if (!await WaitForDriverReleaseAsync(
                    driverToWait!, deadline, cancellationToken))
                {
                    return false;
                }
            }
        }

        internal async Task StopSessionAsync(SessionDriver driver,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                await _pool.StopSessionAsync(driver, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        internal async Task ForceStopSessionAsync(SessionDriver driver,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                await _pool.ForceStopSessionAsync(driver, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<int> CleanupInactiveBackendsAsync(
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var cutoff = _timeProvider.GetUtcNow() - _backendInactivityTimeout;
                return await _pool.CleanupInactiveBackendsAsync(
                    cutoff, cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                await _backendCleanupShutdown.CancelAsync();
                await _backendCleanupLoop;
                await _pool.DisposeAsync();
            }
            finally
            {
                _gate.Release();
            }
            _backendCleanupShutdown.Dispose();
        }

        internal void ReleaseDriver(SessionDriver driver)
        {
            _pool.ReleaseDriver(driver);
        }

        internal async Task TrimColdBackendsAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_disposed)
                {
                    return;
                }
                await _pool.TrimColdBackendsAsync(CancellationToken.None);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<SessionDriver?> OpenSessionCoreAsync(string sessionId,
            BackendProfile? profile, TimeSpan waitTimeout,
            CancellationToken cancellationToken)
        {
            var normalizedSessionId =
                SessionIdentity.NormalizeSessionId(sessionId);
            var targetProfile = profile ?? _defaultProfile;
            var targetProfileKey = targetProfile is null
                ? null
                : SessionIdentity.GetProfileKey(targetProfile);
            var deadline = GetDeadline(waitTimeout);

            while (true)
            {
                SessionDriver? driverToWait = null;
                await _gate.WaitAsync(cancellationToken);
                try
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);

                    var bound = _pool.GetBinding(normalizedSessionId);
                    if (bound is not null && !bound.Controller.IsRunning)
                    {
                        await _pool.DiscardEntryAsync(bound);
                        bound = null;
                    }

                    if (bound?.Driver is not null)
                    {
                        if (waitTimeout == TimeSpan.Zero)
                        {
                            return null;
                        }
                        driverToWait = bound.Driver;
                    }
                    else
                    {
                        if (bound is not null)
                        {
                            if (targetProfileKey is null ||
                                targetProfileKey == bound.ProfileKey)
                            {
                                var driver = _pool.BindSession(
                                    bound, normalizedSessionId, this);
                                await _pool.EnforceHotQuotaAsync(
                                    _maxHotBackends, cancellationToken);
                                return driver;
                            }
                            await _pool.StopSessionAsync(
                                normalizedSessionId, cancellationToken);
                        }

                        if (targetProfile is null)
                        {
                            throw new InvalidOperationException(
                                "No default backend profile is configured.");
                        }
                        return await OpenSessionOnBackendAsync(
                            normalizedSessionId,
                            targetProfile,
                            targetProfileKey!,
                            cancellationToken);
                    }
                }
                finally
                {
                    _gate.Release();
                }

                if (!await WaitForDriverReleaseAsync(
                    driverToWait!, deadline, cancellationToken))
                {
                    return null;
                }
            }
        }

        private DateTimeOffset? GetDeadline(TimeSpan timeout)
        {
            return timeout == Timeout.InfiniteTimeSpan
                ? null
                : _timeProvider.GetUtcNow() + timeout;
        }

        private async Task<bool> WaitForDriverReleaseAsync(SessionDriver driver,
            DateTimeOffset? deadline, CancellationToken cancellationToken)
        {
            if (deadline is null)
            {
                await driver.WaitForReleaseAsync(cancellationToken);
                return true;
            }

            var remaining = deadline.Value - _timeProvider.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                return false;
            }
            try
            {
                await driver.WaitForReleaseAsync(cancellationToken)
                    .WaitAsync(remaining, _timeProvider, cancellationToken);
                return true;
            }
            catch (TimeoutException)
            {
                return false;
            }
        }

        private static void ValidateTimeout(TimeSpan timeout)
        {
            if (timeout < TimeSpan.Zero && timeout != Timeout.InfiniteTimeSpan)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(timeout), "The timeout must not be negative.");
            }
        }

        private async Task<SessionDriver> OpenSessionOnBackendAsync(
            string sessionId, BackendProfile targetProfile, string profileKey,
            CancellationToken cancellationToken)
        {
            await _pool.WaitForPendingCleanupsAsync(cancellationToken);
            var entry = await _pool.FindColdBackendAsync(
                profileKey, disallowHot: false, cancellationToken);
            if (entry is null)
            {
                entry = await _pool.StartBackendAsync(
                    targetProfile, profileKey, disallowHot: false,
                    cancellationToken);
            }
            else
            {
                _pool.DetachCurrentSession(entry);
            }

            try
            {
                entry.Touch();
                await entry.Controller.SendAsync<string>(
                    "OpenSession", [sessionId], cancellationToken);
            }
            catch (Exception)
                when (entry.Removed || !entry.Controller.IsRunning)
            {
                await _pool.DiscardEntryAsync(entry);
                throw;
            }

            var driver = _pool.BindSession(entry, sessionId, this);
            await _pool.EnforceHotQuotaAsync(
                _maxHotBackends, cancellationToken);
            return driver;
        }

        private async Task<SessionDriver> CreateSessionCoreAsync(
            BackendProfile? profile, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                var targetProfile = profile ?? _defaultProfile
                    ?? throw new InvalidOperationException(
                        "No default backend profile is configured.");
                var profileKey = SessionIdentity.GetProfileKey(targetProfile);
                await _pool.WaitForPendingCleanupsAsync(cancellationToken);
                var entry = await _pool.FindColdBackendAsync(
                    profileKey, disallowHot: false, cancellationToken);
                if (entry is null)
                {
                    entry = await _pool.StartBackendAsync(
                        targetProfile, profileKey, disallowHot: false,
                        cancellationToken);
                }
                else
                {
                    _pool.DetachCurrentSession(entry);
                }

                string sessionId;
                try
                {
                    entry.Touch();
                    sessionId = await entry.Controller.SendAsync<string>(
                        "CreateSession", [], cancellationToken);
                }
                catch (Exception)
                    when (entry.Removed || !entry.Controller.IsRunning)
                {
                    await _pool.DiscardEntryAsync(entry);
                    throw;
                }

                var driver = _pool.BindSession(
                    entry,
                    SessionIdentity.NormalizeSessionId(sessionId),
                    this);
                await _pool.EnforceHotQuotaAsync(
                    _maxHotBackends, cancellationToken);
                return driver;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task CleanupInactiveBackendsLoopAsync()
        {
            using var timer = new PeriodicTimer(
                _backendCleanupInterval, _timeProvider);
            try
            {
                while (await timer.WaitForNextTickAsync(
                    _backendCleanupShutdown.Token))
                {
                    await CleanupInactiveBackendsAsync(
                        _backendCleanupShutdown.Token);
                }
            }
            catch (OperationCanceledException)
                when (_backendCleanupShutdown.IsCancellationRequested)
            {
            }
        }
    }
}
