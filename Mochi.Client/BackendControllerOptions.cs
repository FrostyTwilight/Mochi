namespace Mochi.Client
{
    public sealed class BackendControllerOptions
    {
        public required string BackendAssemblyPath { get; init; }
        public required string WorkingDirectory { get; init; }
        public required string SnapshotPath { get; init; }
    }
}
