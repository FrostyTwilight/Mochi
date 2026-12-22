namespace Mochi.Client
{
    public sealed class BackendControllerOptions
    {
        public required string BackendExecutablePath { get; init; }
        public required string WorkingDirectory { get; init; }
        public required string SnapshotPath { get; init; }
        public string? PipeName { get; init; }

        /// <summary>
        /// The API key passed to the backend. When null, the child process inherits
        /// MOCHI_BACKEND_API_KEY from the current process environment.
        /// </summary>
        public string? ApiKey { get; init; }
    }
}
