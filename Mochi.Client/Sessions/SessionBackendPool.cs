using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;

namespace Mochi.Client.Sessions
{
    /// <summary>
    /// Owns the backends and their session bindings. Allocation is serialized by
    /// SessionRuntime; this class only protects the state shared with event pumps.
    /// </summary>
    internal sealed class SessionBackendPool(
        IBackendFactory backendFactory,
        TimeProvider timeProvider) : IAsyncDisposable
    {
        private readonly Lock _stateLock = new();
        private readonly List<PooledBackend> _backends = [];
        private readonly List<Task> _pendingCleanups = [];
        private readonly Dictionary<string, PooledBackend> _sessions =
            new(StringComparer.Ordinal);

        public PooledBackend? GetBinding(string sessionId)
        {
            lock (_stateLock)
            {
                _sessions.TryGetValue(sessionId, out var entry);
                return entry;
            }
        }

        public void DetachCurrentSession(PooledBackend entry)
        {
            lock (_stateLock)
            {
                if (entry.SessionId is { } sessionId &&
                    _sessions.TryGetValue(sessionId, out var bound) &&
                    ReferenceEquals(bound, entry))
                {
                    _sessions.Remove(sessionId);
                }
                entry.SessionId = null;
            }
        }

        public SessionDriver BindSession(PooledBackend entry, string sessionId,
            SessionRuntime runtime)
        {
            lock (_stateLock)
            {
                if (entry.Removed)
                {
                    throw new InvalidOperationException(
                        "The backend stopped while opening the session.");
                }

                var driver = new SessionDriver(entry.Controller, runtime,
                    entry.Touch, sessionId);
                entry.SessionId = sessionId;
                entry.Driver = driver;
                _sessions[sessionId] = entry;
                return driver;
            }
        }

        public SessionDriver BindUnboundDriver(PooledBackend entry,
            SessionRuntime runtime)
        {
            lock (_stateLock)
            {
                if (entry.Removed)
                {
                    throw new InvalidOperationException(
                        "The backend stopped before it could be opened.");
                }

                var driver = new SessionDriver(entry.Controller, runtime,
                    entry.Touch, sessionId: null);
                entry.Driver = driver;
                return driver;
            }
        }

        public async Task<PooledBackend?> FindColdBackendAsync(string profileKey,
            bool disallowHot, CancellationToken cancellationToken)
        {
            PooledBackend[] candidates;
            lock (_stateLock)
            {
                candidates = [.. _backends];
            }

            PooledBackend? prohibited = null;
            foreach (var entry in candidates)
            {
                lock (_stateLock)
                {
                    // A backend with an active driver is never reusable, even when cold.
                    if (entry.Removed || entry.ProfileKey != profileKey ||
                        entry.Driver is not null)
                    {
                        continue;
                    }
                }
                if (!await RefreshStatusAsync(entry, cancellationToken))
                {
                    continue;
                }
                if (entry.IsHot)
                {
                    continue;
                }
                if (disallowHot)
                {
                    if (entry.HotProhibited)
                    {
                        return entry;
                    }
                    continue;
                }
                if (!entry.HotProhibited)
                {
                    return entry;
                }
                prohibited ??= entry;
            }
            return prohibited;
        }

        public async Task<PooledBackend> StartBackendAsync(BackendProfile profile,
            string profileKey, bool disallowHot,
            CancellationToken cancellationToken)
        {
            await new BackendSnapshotService(profile.SnapshotPath)
                .WriteAsync(profile.Config, cancellationToken);
            var controller = backendFactory.Create(profile);
            try
            {
                await controller.StartAsync(cancellationToken);
                if (disallowHot &&
                    !await controller.SendAsync<bool>("ProhibitHot", cancellationToken))
                {
                    throw new InvalidOperationException(
                        "The new backend is already hot.");
                }
            }
            catch
            {
                await controller.DisposeAsync();
                throw;
            }

            var entry = new PooledBackend(
                controller, profileKey, timeProvider)
            {
                HotProhibited = disallowHot
            };
            entry.PumpTask = PumpAsync(entry);
            lock (_stateLock)
            {
                _backends.Add(entry);
            }
            return entry;
        }

        private async Task<bool> RefreshStatusAsync(PooledBackend entry,
            CancellationToken cancellationToken)
        {
            if (entry.Removed)
            {
                return false;
            }
            if (!entry.Controller.IsRunning)
            {
                await DiscardEntryAsync(entry);
                return false;
            }
            try
            {
                var status = await entry.Controller.GetStatusAsync(cancellationToken);
                if (entry.Removed)
                {
                    return false;
                }
                entry.IsHot = status.IsHot;
                return true;
            }
            catch (Exception) when (entry.Removed || !entry.Controller.IsRunning)
            {
                await DiscardEntryAsync(entry);
                return false;
            }
        }

        public async Task<int> EnforceHotQuotaAsync(int maxHotBackends,
            CancellationToken cancellationToken)
        {
            PooledBackend[] candidates;
            lock (_stateLock)
            {
                candidates = [.. _backends];
            }
            foreach (var entry in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!entry.Removed &&
                    (entry.Driver is null || entry.Driver.IsIdle))
                {
                    await RefreshStatusAsync(entry, cancellationToken);
                }
            }

            PooledBackend[] live;
            lock (_stateLock)
            {
                live = [.. _backends];
            }
            var excess = live.Count(entry => entry.IsHot) - maxHotBackends;
            if (excess <= 0)
            {
                return 0;
            }

            var victims = live
                .Where(entry => entry.IsHot && entry.Driver is null)
                .OrderBy(entry => entry.LastActivityAt)
                .ThenBy(entry => entry.SessionId ?? "", StringComparer.Ordinal)
                .Take(excess)
                .ToArray();
            var cleaned = 0;
            foreach (var victim in victims)
            {
                lock (_stateLock)
                {
                    if (victim.Removed || victim.Driver is not null)
                    {
                        continue;
                    }
                    RemoveEntryLocked(victim, stopping: true);
                }
                await DisposeStoppedEntryAsync(victim);
                cleaned++;
            }
            return cleaned;
        }

        public async Task<int> TrimColdBackendsAsync(
            CancellationToken cancellationToken)
        {
            PooledBackend[] candidates;
            lock (_stateLock)
            {
                candidates = [.. _backends.Where(entry => entry.Driver is null)];
            }
            foreach (var entry in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await RefreshStatusAsync(entry, cancellationToken);
            }

            PooledBackend[] live;
            lock (_stateLock)
            {
                live = [.. _backends];
            }
            var victims = live
                .Where(entry => !entry.IsHot && entry.Driver is null)
                .GroupBy(entry => (entry.ProfileKey, entry.HotProhibited))
                .SelectMany(group => group
                    .OrderBy(entry => entry.LastActivityAt)
                    .ThenBy(entry => entry.SessionId ?? "", StringComparer.Ordinal)
                    .Skip(1))
                .ToArray();
            var cleaned = 0;
            foreach (var victim in victims)
            {
                lock (_stateLock)
                {
                    if (victim.Removed || victim.Driver is not null || victim.IsHot)
                    {
                        continue;
                    }
                    RemoveEntryLocked(victim, stopping: true);
                }
                await DisposeStoppedEntryAsync(victim);
                cleaned++;
            }
            return cleaned;
        }

        public async Task DiscardEntryAsync(PooledBackend entry)
        {
            SessionDriver? driver = null;
            Task? cleanup;
            lock (_stateLock)
            {
                if (entry.Removed)
                {
                    cleanup = entry.Cleanup.Task;
                }
                else
                {
                    driver = RemoveEntryLocked(entry, stopping: true);
                    cleanup = null;
                }
            }
            if (cleanup is not null)
            {
                await cleanup;
                return;
            }

            driver?.Invalidate(new InvalidOperationException(
                "The backend serving this session is no longer running."));
            await DisposeStoppedEntryAsync(entry);
        }

        public async Task StopSessionAsync(string sessionId,
            CancellationToken cancellationToken)
        {
            PooledBackend? entry;
            lock (_stateLock)
            {
                _sessions.TryGetValue(sessionId, out entry);
                if (entry is not null)
                {
                    if (entry.Driver is not null)
                    {
                        throw new InvalidOperationException(
                            $"Session '{sessionId}' has an active driver. " +
                            "Dispose the driver before stopping the backend.");
                    }
                    RemoveEntryLocked(entry, stopping: true);
                }
            }
            if (entry is null)
            {
                await WaitForPendingCleanupsAsync(cancellationToken);
                return;
            }

            await DisposeStoppedEntryAsync(entry);
        }

        public async Task StopSessionAsync(SessionDriver driver,
            CancellationToken cancellationToken)
        {
            PooledBackend? entry;
            lock (_stateLock)
            {
                entry = FindEntryByDriverLocked(driver);
                if (entry is not null)
                {
                    RemoveEntryLocked(entry, stopping: true);
                }
            }
            if (entry is null)
            {
                await WaitForPendingCleanupsAsync(cancellationToken);
                return;
            }

            driver.Invalidate();
            await DisposeStoppedEntryAsync(entry);
        }

        public async Task ForceStopSessionAsync(string sessionId,
            CancellationToken cancellationToken)
        {
            PooledBackend? entry;
            SessionDriver? driver = null;
            lock (_stateLock)
            {
                if (_sessions.TryGetValue(sessionId, out entry))
                {
                    driver = RemoveEntryLocked(entry, stopping: true);
                }
                else
                {
                    entry = null;
                }
            }
            if (entry is null)
            {
                await WaitForPendingCleanupsAsync(cancellationToken);
                return;
            }

            entry.Controller.Kill();
            driver?.Invalidate();
            await DisposeStoppedEntryAsync(entry);
        }

        public async Task ForceStopSessionAsync(SessionDriver driver,
            CancellationToken cancellationToken)
        {
            PooledBackend? entry;
            SessionDriver? current = null;
            lock (_stateLock)
            {
                entry = FindEntryByDriverLocked(driver);
                if (entry is not null)
                {
                    current = RemoveEntryLocked(entry, stopping: true);
                }
            }
            if (entry is null)
            {
                await WaitForPendingCleanupsAsync(cancellationToken);
                return;
            }

            entry.Controller.Kill();
            current?.Invalidate();
            await DisposeStoppedEntryAsync(entry);
        }

        public async Task<int> CleanupInactiveBackendsAsync(
            DateTimeOffset cutoff, CancellationToken cancellationToken)
        {
            var cleaned = await TrimColdBackendsAsync(cancellationToken);
            PooledBackend[] candidates;
            lock (_stateLock)
            {
                candidates = [.. _backends];
            }

            foreach (var entry in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SessionDriver? driver;
                lock (_stateLock)
                {
                    if (entry.Removed || entry.LastActivityAt > cutoff)
                    {
                        continue;
                    }
                    if (entry.Driver is { } current && !current.IsIdle)
                    {
                        continue;
                    }
                    driver = RemoveEntryLocked(entry, stopping: true);
                }

                driver?.Invalidate(new InvalidOperationException(
                    "The backend was stopped after being inactive."));
                await DisposeStoppedEntryAsync(entry);
                cleaned++;
            }
            return cleaned;
        }

        public void ReleaseDriver(SessionDriver driver)
        {
            lock (_stateLock)
            {
                var entry = FindEntryByDriverLocked(driver);
                if (entry is not null)
                {
                    entry.Driver = null;
                }
            }
        }

        public async Task WaitForPendingCleanupsAsync(
            CancellationToken cancellationToken)
        {
            Task[] tasks;
            lock (_stateLock)
            {
                _pendingCleanups.RemoveAll(task => task.IsCompleted);
                tasks = [.. _pendingCleanups];
            }
            if (tasks.Length != 0)
            {
                await Task.WhenAll(tasks).WaitAsync(cancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            PooledBackend[] entries;
            SessionDriver?[] drivers;
            lock (_stateLock)
            {
                entries = [.. _backends];
                drivers = new SessionDriver?[entries.Length];
                for (var i = 0; i < entries.Length; i++)
                {
                    drivers[i] = RemoveEntryLocked(entries[i], stopping: true);
                }
                _sessions.Clear();
            }

            foreach (var driver in drivers)
            {
                driver?.Invalidate();
            }
            foreach (var entry in entries)
            {
                await DisposeStoppedEntryAsync(entry);
            }
            await WaitForPendingCleanupsAsync(CancellationToken.None);
        }

        private async Task BackendEndedAsync(PooledBackend entry, Exception? failure)
        {
            SessionDriver? driver;
            lock (_stateLock)
            {
                if (entry.Removed)
                {
                    return;
                }
                driver = RemoveEntryLocked(entry, stopping: false);
            }

            driver?.Invalidate(failure);
            try
            {
                await entry.Controller.DisposeAsync();
            }
            finally
            {
                entry.Cleanup.TrySetResult();
            }
        }

        private async Task PumpAsync(PooledBackend entry)
        {
            Exception? failure = null;
            try
            {
                await foreach (var ev in entry.Controller.GlobalEvents.ReadAllAsync())
                {
                    entry.Touch();
                    lock (_stateLock)
                    {
                        if (!entry.Removed && entry.Driver is { } driver &&
                            driver.SessionId == ev.SessionId)
                        {
                            driver.Publish(ev);
                        }
                    }
                }
            }
            catch (Exception exception)
            {
                failure = exception;
            }
            finally
            {
                bool stopping;
                lock (_stateLock)
                {
                    stopping = entry.Stopping;
                }
                if (!stopping)
                {
                    await BackendEndedAsync(entry, failure);
                }
            }
        }

        private PooledBackend? FindEntryByDriverLocked(SessionDriver driver)
        {
            return _backends.FirstOrDefault(
                entry => ReferenceEquals(entry.Driver, driver));
        }

        private SessionDriver? RemoveEntryLocked(PooledBackend entry, bool stopping)
        {
            if (entry.Removed)
            {
                return null;
            }
            entry.Removed = true;
            entry.Stopping = stopping;
            if (entry.SessionId is { } sessionId &&
                _sessions.TryGetValue(sessionId, out var bound) &&
                ReferenceEquals(bound, entry))
            {
                _sessions.Remove(sessionId);
            }
            entry.SessionId = null;
            var driver = entry.Driver;
            entry.Driver = null;
            _backends.Remove(entry);
            _pendingCleanups.Add(entry.Cleanup.Task);
            return driver;
        }

        private async Task DisposeStoppedEntryAsync(PooledBackend entry)
        {
            try
            {
                await entry.Controller.DisposeAsync();
            }
            finally
            {
                entry.Cleanup.TrySetResult();
            }
            await entry.PumpTask;
        }
    }
}
