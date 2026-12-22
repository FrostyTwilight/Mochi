namespace Mochi.Client.Sessions
{
    public interface ISessionRuntime : IAsyncDisposable
    {
        Task<SessionDriver> OpenSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);
        Task<SessionDriver> OpenSessionAsync(string sessionId, BackendProfile profile,
            CancellationToken cancellationToken = default);
        Task<SessionDriver?> TryOpenSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);
        Task<SessionDriver?> TryOpenSessionAsync(string sessionId, TimeSpan timeout,
            CancellationToken cancellationToken = default);
        Task<SessionDriver?> TryOpenSessionAsync(string sessionId, BackendProfile profile,
            CancellationToken cancellationToken = default);
        Task<SessionDriver?> TryOpenSessionAsync(string sessionId, BackendProfile profile,
            TimeSpan timeout, CancellationToken cancellationToken = default);
        Task<SessionDriver> CreateSessionAsync(
            CancellationToken cancellationToken = default);
        Task<SessionDriver> CreateSessionAsync(BackendProfile profile,
            CancellationToken cancellationToken = default);
        Task<SessionDriver> OpenColdBackend(
            CancellationToken cancellationToken = default);
        Task StopSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);
        Task<bool> TryStopSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);
        Task<bool> TryStopSessionAsync(string sessionId, TimeSpan timeout,
            CancellationToken cancellationToken = default);
        Task ForceStopSessionAsync(string sessionId,
            CancellationToken cancellationToken = default);
        Task<int> CleanupInactiveBackendsAsync(
            CancellationToken cancellationToken = default);
    }
}
