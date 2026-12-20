using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal static class SessionMetadataFile
    {
        public const string FileName = "metadata.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true,
            PropertyNameCaseInsensitive = true
        };

        public static async Task<SessionMetadata> ReadAsync(string path, string sessionId,
            CancellationToken cancellationToken)
        {
            string json;
            await using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096,
                FileOptions.Asynchronous | FileOptions.SequentialScan))
            using (var reader = new StreamReader(stream))
            {
                json = await reader.ReadToEndAsync(cancellationToken);
            }

            var metadata = JsonSerializer.Deserialize<SessionMetadata>(json, JsonOptions)
                ?? throw new InvalidDataException($"The metadata file '{path}' is empty.");
            metadata.SessionId = sessionId;
            metadata.SummaryName ??= "";
            if (metadata.CreatedAt <= 0)
            {
                metadata.CreatedAt = new DateTimeOffset(
                    Directory.GetCreationTimeUtc(Path.GetDirectoryName(path)!))
                    .ToUnixTimeMilliseconds();
            }
            return metadata;
        }

        public static async Task WriteAsync(string path, SessionMetadata metadata,
            CancellationToken cancellationToken)
        {
            // The session lock guarantees this backend is the only writer.
            await File.WriteAllTextAsync(path,
                JsonSerializer.Serialize(metadata, JsonOptions), cancellationToken);
        }
    }
}
