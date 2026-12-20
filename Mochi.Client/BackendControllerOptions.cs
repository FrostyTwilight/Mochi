namespace Mochi.Client
{
    public sealed class BackendControllerOptions
    {
        public required string BackendExecutablePath { get; init; }
        public required string WorkingDirectory { get; init; }
        public required string SnapshotPath { get; init; }
        public string? PipeName { get; init; }
    }
}
