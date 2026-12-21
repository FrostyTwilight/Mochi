using Mochi.Protocol.Backend;

namespace Mochi.Client.Sessions
{
    /// <summary>
    /// The startup configuration of a family of interchangeable backends.
    /// Backends from different profiles are never reused for one another.
    /// </summary>
    public sealed class BackendProfile
    {
        public required string BackendExecutablePath { get; init; }
        public required string WorkingDirectory { get; init; }
        public required string SnapshotPath { get; init; }
        public BackendConfig Config { get; init; } = new();
    }
}
