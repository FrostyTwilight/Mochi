using Mochi.Protocol.Sessions;
using System;
using System.Text.Json;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal static class SessionMetadataFile
    {
        public const string FileName = "metadata.json";

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            WriteIndented = true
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

            var metadata = JsonSerializer.Deserialize<SessionMetadata>(json, JsonOptions)!;
            metadata.SessionId = sessionId;
            return metadata;
        }

        public static async Task WriteAsync(string path, SessionMetadata metadata,
            CancellationToken cancellationToken)
        {
            // The session lock guarantees this backend is the only writer. Replace
            // the file atomically so readers can see either the old or new metadata.
            var temporaryPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temporaryPath,
                    JsonSerializer.Serialize(metadata, JsonOptions), cancellationToken);
                File.Move(temporaryPath, path, overwrite: true);
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
