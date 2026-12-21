using Mochi.Protocol.Backend;
using System.Text.Json;

namespace Mochi.Client
{
    public sealed class BackendSnapshotService(string snapshotPath)
    {
        private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
        {
            WriteIndented = true
        };

        private readonly string _snapshotPath = Path.GetFullPath(snapshotPath);

        public async Task WriteAsync(BackendConfig snapshot,
            CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_snapshotPath)!);
            var json = JsonSerializer.Serialize(new { app = snapshot }, SnapshotJsonOptions);
            await File.WriteAllTextAsync(_snapshotPath, json, cancellationToken);
        }
    }
}
