using Mochi.Protocol.Sessions;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal sealed class SessionMetadataService(
        SessionFileService _file,
        SessionCatalogService _catalog)
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private SessionMetadata? _metadata;

        public async Task<SessionMetadata> GetAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                return await GetCoreAsync(cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Stores the summary only if this session does not have one yet. This is
        /// what makes the summary belong to the first user ask even when multiple
        /// messages are appended concurrently.
        /// </summary>
        public async Task<bool> TrySetSummaryAsync(string summaryName,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var metadata = await GetCoreAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(metadata.SummaryName))
                {
                    return false;
                }

                metadata.SummaryName = summaryName;
                await SessionMetadataFile.WriteAsync(GetMetadataPath(), metadata,
                    cancellationToken);
                await _catalog.UpdateSummaryAsync(metadata.SessionId, summaryName,
                    cancellationToken);
                return true;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<SessionMetadata> GetCoreAsync(CancellationToken cancellationToken)
        {
            if (_metadata is not null)
            {
                return _metadata;
            }

            var sessionId = _file.SessionId;
            if (!Guid.TryParseExact(sessionId, "N", out _))
            {
                throw new InvalidOperationException("The session must be opened before loading metadata.");
            }

            var path = GetMetadataPath();
            SessionMetadata metadata;
            if (File.Exists(path))
            {
                metadata = await SessionMetadataFile.ReadAsync(path, sessionId, cancellationToken);
            }
            else
            {
                metadata = new SessionMetadata
                {
                    SessionId = sessionId,
                    SummaryName = "",
                    CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                await SessionMetadataFile.WriteAsync(path, metadata, cancellationToken);
            }

            await _catalog.UpsertSessionAsync(metadata, cancellationToken);
            _metadata = metadata;
            return metadata;
        }

        private string GetMetadataPath()
        {
            return _file.GetFullPath(SessionMetadataFile.FileName);
        }
    }
}
