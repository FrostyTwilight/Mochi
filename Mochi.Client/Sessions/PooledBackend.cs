namespace Mochi.Client.Sessions
{
    internal sealed class PooledBackend(
        BackendController controller,
        string profileKey,
        TimeProvider timeProvider)
    {
        private long _lastActivityTicks = timeProvider.GetUtcNow().UtcTicks;

        public BackendController Controller { get; } = controller;
        public string ProfileKey { get; } = profileKey;
        public DateTimeOffset LastActivityAt =>
            new(Volatile.Read(ref _lastActivityTicks), TimeSpan.Zero);
        public string? SessionId { get; set; }
        public SessionDriver? Driver { get; set; }
        public bool IsHot { get; set; }
        public bool HotProhibited { get; set; }
        public bool Removed { get; set; }
        public bool Stopping { get; set; }
        public Task PumpTask { get; set; } = Task.CompletedTask;
        public TaskCompletionSource Cleanup { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Touch()
        {
            Interlocked.Exchange(ref _lastActivityTicks,
                timeProvider.GetUtcNow().UtcTicks);
        }
    }
}
