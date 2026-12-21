namespace Mochi.Client.Sessions
{
    internal sealed class PooledBackend(BackendController controller, string profileKey)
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
