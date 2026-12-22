using Mochi.Protocol.Sessions;
using Mochi.Protocol.Events;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal sealed class SessionMetadataService(
        SessionFileService _file,
        SessionCatalogService _catalog,
        GlobalEventService _events)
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
        /// Stores the conversation title only if this session does not have one yet.
        /// </summary>
        public async Task SetSummaryIfEmptyAsync(string summaryName,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var metadata = await GetCoreAsync(cancellationToken);
                if (!string.IsNullOrWhiteSpace(metadata.SummaryName))
                {
                    return;
                }

                metadata.SummaryName = summaryName;
                await SessionMetadataFile.WriteAsync(GetMetadataPath(), metadata,
                    cancellationToken);
                await _catalog.UpdateSummaryAsync(metadata.SessionId, summaryName,
                    cancellationToken);
                PublishMetadataChanged(metadata);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task SetInvalidAsync(bool isInvalid,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var metadata = await GetCoreAsync(cancellationToken);
                if (metadata.IsInvalid == isInvalid)
                {
                    return;
                }

                metadata.IsInvalid = isInvalid;
                await SessionMetadataFile.WriteAsync(GetMetadataPath(), metadata,
                    cancellationToken);
                await _catalog.UpsertSessionAsync(metadata, cancellationToken);
                PublishMetadataChanged(metadata);
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// Writes metadata for a fork created by the owning manager. The destination session
        /// must already be locked and must not have metadata yet.
        /// </summary>
        public async Task<SessionMetadata> CreateForkAsync(SessionMetadata source,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var metadata = new SessionMetadata
                {
                    SessionId = _file.SessionId,
                    SummaryName = source.SummaryName,
                    Workspace = source.Workspace,
                    CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };
                await SessionMetadataFile.WriteAsync(GetMetadataPath(), metadata,
                    cancellationToken);
                await _catalog.UpsertSessionAsync(metadata, cancellationToken);
                _metadata = metadata;
                return metadata;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task EnsureValidAsync(CancellationToken cancellationToken = default)
        {
            var metadata = await GetAsync(cancellationToken);
            if (metadata.IsInvalid)
            {
                throw new InvalidOperationException(
                    "The session is invalid because the model input limit was exceeded. " +
                    "Add a compact message with AddCompactText or run CompactAgent " +
                    "before continuing.");
            }
        }

        public async Task<SessionMetadata> SetAsync(SessionMetadata metadata,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var current = await GetCoreAsync(cancellationToken);
                if (metadata.SessionId != current.SessionId ||
                    metadata.CreatedAt != current.CreatedAt)
                {
                    throw new InvalidOperationException(
                        "SessionId and CreatedAt cannot be changed.");
                }

                current.Parent = metadata.Parent;
                current.SummaryName = metadata.SummaryName;
                current.Workspace = metadata.Workspace;
                // IsInvalid is controlled by the backend and cannot be changed this way.
                await SessionMetadataFile.WriteAsync(GetMetadataPath(), current,
                    cancellationToken);
                await _catalog.UpsertSessionAsync(current, cancellationToken);
                PublishMetadataChanged(current);
                return current;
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

        private void PublishMetadataChanged(SessionMetadata metadata)
        {
            _events.Publish(new()
            {
                Kind = GlobalEvent.EventKind.MetadataChanged,
                SessionId = metadata.SessionId,
                Metadata = metadata
            });
        }
    }
}
