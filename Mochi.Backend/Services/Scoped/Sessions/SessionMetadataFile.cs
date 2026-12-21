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
            var metadata = await DeserializeAsync(path, cancellationToken);
            metadata.SessionId = sessionId;
            return metadata;
        }

        /// <summary>
        /// Reads metadata for the catalog rebuild. Returns null when the file is
        /// missing required values or belongs to a different session.
        /// </summary>
        public static async Task<SessionMetadata?> TryReadCatalogEntryAsync(string path,
            string sessionId, CancellationToken cancellationToken)
        {
            SessionMetadata metadata;
            try
            {
                metadata = await DeserializeAsync(path, cancellationToken);
            }
            catch (JsonException)
            {
                return null;
            }

            if (metadata.SessionId != sessionId ||
                metadata.Parent is null ||
                metadata.SummaryName is null ||
                metadata.Workspace is null ||
                metadata.CreatedAt <= 0)
            {
                return null;
            }
            return metadata;
        }

        private static async Task<SessionMetadata> DeserializeAsync(string path,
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

            return JsonSerializer.Deserialize<SessionMetadata>(json, JsonOptions)
                ?? throw new JsonException("The metadata file contains no session metadata.");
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
