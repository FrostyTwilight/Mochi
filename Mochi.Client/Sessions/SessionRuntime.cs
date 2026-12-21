using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Mochi.Client.Sessions
{
    /// <summary>
    /// Owns the backends of one client and enforces the session/backend binding rules.
    /// Every session has at most one driver; every backend serves at most one session.
    /// </summary>
    public sealed class SessionRuntime : ISessionRuntime
    {
        private readonly Lock _stateLock = new();
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly List<BackendEntry> _backends = [];
        private readonly List<Task> _pendingCleanups = [];
        private readonly Dictionary<string, BackendEntry> _sessions =
            new(StringComparer.Ordinal);
        private readonly IBackendFactory _backendFactory;
        private readonly BackendProfile? _defaultProfile;
        private bool _disposed;

        public SessionRuntime(IOptions<SessionRuntimeOptions> options,
            IBackendFactory backendFactory)
        {
            _backendFactory = backendFactory;
            _defaultProfile = options.Value.DefaultProfile;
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
            var normalizedSessionId = NormalizeSessionId(sessionId);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                BackendEntry? entry;
                lock (_stateLock)
                {
                    _sessions.TryGetValue(normalizedSessionId, out entry);
                    if (entry is not null)
                    {
                        if (entry.Driver is not null)
                        {
                            throw new InvalidOperationException(
                                $"Session '{normalizedSessionId}' has an active driver. " +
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

                BackendEntry? entry;
                lock (_stateLock)
                {
                    _sessions.TryGetValue(driver.SessionId, out entry);
                    if (entry is null || !ReferenceEquals(entry.Driver, driver))
                    {
                        entry = null;
                    }
                    else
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

                BackendEntry[] entries;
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
                await WaitForPendingCleanupsAsync(CancellationToken.None);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<SessionDriver> OpenSessionCoreAsync(string sessionId,
            BackendProfile? profile, CancellationToken cancellationToken)
        {
            var normalizedSessionId = NormalizeSessionId(sessionId);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                var requestedProfileKey = profile is null ? null : GetProfileKey(profile);
                BackendEntry? bound;
                lock (_stateLock)
                {
                    _sessions.TryGetValue(normalizedSessionId, out bound);
                }

                if (bound is not null)
                {
                    if (!bound.Controller.IsRunning)
                    {
                        await DiscardEntryAsync(bound);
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
                        return BindSession(bound, normalizedSessionId);
                    }
                }

                await WaitForPendingCleanupsAsync(cancellationToken);
                var targetProfile = profile ?? _defaultProfile
                    ?? throw new InvalidOperationException(
                        "No default backend profile is configured.");
                var profileKey = requestedProfileKey ?? GetProfileKey(targetProfile);
                var entry = await FindColdBackendAsync(profileKey, cancellationToken);
                if (entry is null)
                {
                    entry = await StartBackendAsync(targetProfile, profileKey, cancellationToken);
                }
                else
                {
                    DetachCurrentSession(entry);
                }

                try
                {
                    await entry.Controller.SendAsync<string>(
                        "OpenSession", [normalizedSessionId], cancellationToken);
                }
                catch (Exception) when (entry.Removed || !entry.Controller.IsRunning)
                {
                    await DiscardEntryAsync(entry);
                    throw;
                }

                return BindSession(entry, normalizedSessionId);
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
                var profileKey = GetProfileKey(targetProfile);
                await WaitForPendingCleanupsAsync(cancellationToken);
                var entry = await FindColdBackendAsync(profileKey, cancellationToken);
                if (entry is null)
                {
                    entry = await StartBackendAsync(targetProfile, profileKey, cancellationToken);
                }
                else
                {
                    DetachCurrentSession(entry);
                }

                string sessionId;
                try
                {
                    sessionId = await entry.Controller.SendAsync<string>(
                        "CreateSession", [], cancellationToken);
                }
                catch (Exception) when (entry.Removed || !entry.Controller.IsRunning)
                {
                    await DiscardEntryAsync(entry);
                    throw;
                }

                return BindSession(entry, NormalizeSessionId(sessionId));
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<BackendEntry?> FindColdBackendAsync(string profileKey,
            CancellationToken cancellationToken)
        {
            BackendEntry[] candidates;
            lock (_stateLock)
            {
                candidates = [.. _backends];
            }

            foreach (var entry in candidates)
            {
                lock (_stateLock)
                {
                    if (entry.Removed || entry.ProfileKey != profileKey ||
                        entry.Driver is not null)
                    {
                        continue;
                    }
                }
                if (!entry.Controller.IsRunning)
                {
                    await DiscardEntryAsync(entry);
                    continue;
                }

                BackendStatus status;
                try
                {
                    status = await entry.Controller.GetStatusAsync(cancellationToken);
                }
                catch (Exception) when (entry.Removed || !entry.Controller.IsRunning)
                {
                    await DiscardEntryAsync(entry);
                    cancellationToken.ThrowIfCancellationRequested();
                    continue;
                }

                if (!status.IsHot)
                {
                    return entry;
                }
            }
            return null;
        }

        private async Task<BackendEntry> StartBackendAsync(BackendProfile profile,
            string profileKey, CancellationToken cancellationToken)
        {
            await new BackendSnapshotService(profile.SnapshotPath)
                .WriteAsync(profile.Config, cancellationToken);
            var controller = _backendFactory.Create(profile);
            try
            {
                await controller.StartAsync(cancellationToken);
            }
            catch
            {
                await controller.DisposeAsync();
                throw;
            }

            var entry = new BackendEntry(controller, profileKey);
            entry.PumpTask = PumpAsync(entry);
            lock (_stateLock)
            {
                _backends.Add(entry);
            }
            return entry;
        }

        private async Task DiscardEntryAsync(BackendEntry entry)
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

        private async Task BackendEndedAsync(BackendEntry entry, Exception? failure)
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

        private async Task PumpAsync(BackendEntry entry)
        {
            Exception? failure = null;
            try
            {
                await foreach (var ev in entry.Controller.GlobalEvents.ReadAllAsync())
                {
                    lock (_stateLock)
                    {
                        if (!entry.Removed && entry.SessionId == ev.SessionId)
                        {
                            entry.Driver?.Publish(ev);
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

        private SessionDriver? RemoveEntryLocked(BackendEntry entry, bool stopping)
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

        private async Task WaitForPendingCleanupsAsync(CancellationToken cancellationToken)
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

        private SessionDriver BindSession(BackendEntry entry, string sessionId)
        {
            lock (_stateLock)
            {
                if (entry.Removed)
                {
                    throw new InvalidOperationException(
                        "The backend stopped while opening the session.");
                }

                var driver = new SessionDriver(entry.Controller, this, sessionId);
                entry.SessionId = sessionId;
                entry.Driver = driver;
                _sessions[sessionId] = entry;
                return driver;
            }
        }

        private void DetachCurrentSession(BackendEntry entry)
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

        internal void ReleaseDriver(SessionDriver driver)
        {
            lock (_stateLock)
            {
                if (_sessions.TryGetValue(driver.SessionId, out var entry) &&
                    ReferenceEquals(entry.Driver, driver))
                {
                    entry.Driver = null;
                }
            }
        }

        private static string NormalizeSessionId(string sessionId)
        {
            return Guid.Parse(sessionId).ToString("N");
        }

        private static string GetProfileKey(BackendProfile profile)
        {
            var identity = JsonSerializer.Serialize(new
            {
                BackendExecutablePath = Path.GetFullPath(profile.BackendExecutablePath),
                WorkingDirectory = Path.GetFullPath(profile.WorkingDirectory),
                profile.Config,
                ApiKey = Environment.GetEnvironmentVariable(
                    BackendProtocol.ApiKeyEnvironmentVariable) ?? ""
            });
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
        }

        private sealed class BackendEntry(BackendController controller, string profileKey)
        {
            public BackendController Controller { get; } = controller;
            public string ProfileKey { get; } = profileKey;
            public string? SessionId { get; set; }
            public SessionDriver? Driver { get; set; }
            public bool Removed { get; set; }
            public bool Stopping { get; set; }
            public Task PumpTask { get; set; } = Task.CompletedTask;
            public TaskCompletionSource Cleanup { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
    }
}
