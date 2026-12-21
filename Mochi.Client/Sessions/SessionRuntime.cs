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

            _defaultProfile = value.DefaultProfile;
            _timeProvider = timeProvider;
            _backendInactivityTimeout = value.BackendInactivityTimeout;
            _backendCleanupInterval = value.BackendCleanupInterval;
            _pool = new SessionBackendPool(backendFactory, timeProvider);
            _backendCleanupLoop = CleanupInactiveBackendsLoopAsync();
        }

        public Task<SessionDriver> OpenSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            return OpenSessionCoreAsync(sessionId, null, cancellationToken);
        }

        public Task<SessionDriver> OpenSessionAsync(string sessionId,
            BackendProfile profile, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(profile);
            return OpenSessionCoreAsync(sessionId, profile, cancellationToken);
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

        public async Task StopSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            var normalizedSessionId =
                SessionIdentity.NormalizeSessionId(sessionId);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                await _pool.StopSessionAsync(
                    normalizedSessionId, cancellationToken);
            }
            finally
            {
                _gate.Release();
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

        private async Task<SessionDriver> OpenSessionCoreAsync(string sessionId,
            BackendProfile? profile, CancellationToken cancellationToken)
        {
            var normalizedSessionId =
                SessionIdentity.NormalizeSessionId(sessionId);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                var requestedProfileKey = profile is null
                    ? null
                    : SessionIdentity.GetProfileKey(profile);
                var bound = _pool.GetBinding(normalizedSessionId);
                if (bound is not null)
                {
                    if (!bound.Controller.IsRunning)
                    {
                        await _pool.DiscardEntryAsync(bound);
                    }
                    else
                    {
                        if (bound.Driver is not null)
                        {
                            throw new InvalidOperationException(
                                $"Session '{normalizedSessionId}' already has an active driver.");
                        }
                        if (requestedProfileKey is not null &&
                            requestedProfileKey != bound.ProfileKey)
                        {
                            throw new InvalidOperationException(
                                $"Session '{normalizedSessionId}' is already bound to " +
                                "a backend with a different configuration.");
                        }
                        return _pool.BindSession(
                            bound, normalizedSessionId, this);
                    }
                }

                await _pool.WaitForPendingCleanupsAsync(cancellationToken);
                var targetProfile = profile ?? _defaultProfile
                    ?? throw new InvalidOperationException(
                        "No default backend profile is configured.");
                var profileKey = requestedProfileKey ??
                    SessionIdentity.GetProfileKey(targetProfile);
                var entry = await _pool.FindColdBackendAsync(
                    profileKey, cancellationToken);
                if (entry is null)
                {
                    entry = await _pool.StartBackendAsync(
                        targetProfile, profileKey, cancellationToken);
                }
                else
                {
                    _pool.DetachCurrentSession(entry);
                }

                try
                {
                    entry.Touch();
                    await entry.Controller.SendAsync<string>(
                        "OpenSession", [normalizedSessionId], cancellationToken);
                }
                catch (Exception)
                    when (entry.Removed || !entry.Controller.IsRunning)
                {
                    await _pool.DiscardEntryAsync(entry);
                    throw;
                }

                return _pool.BindSession(
                    entry, normalizedSessionId, this);
            }
            finally
            {
                _gate.Release();
            }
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
                    profileKey, cancellationToken);
                if (entry is null)
                {
                    entry = await _pool.StartBackendAsync(
                        targetProfile, profileKey, cancellationToken);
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

                return _pool.BindSession(
                    entry,
                    SessionIdentity.NormalizeSessionId(sessionId),
                    this);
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
