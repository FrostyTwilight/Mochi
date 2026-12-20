using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Mochi.Backend.Models.Databases;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Sessions;

namespace Mochi.Backend.Services
{
    /// <summary>
    /// Persists the session table in &lt;data&gt;/sessions.db. The table is populated
    /// by session owners and lazily repaired from session metadata files when entries
    /// or summaries are missing.
    /// </summary>
    internal sealed class SessionCatalogService
    {
        // The catalog is derived from metadata.json, so a schema change discards it
        // and lets the next query rebuild it from the metadata files.
        private const string CatalogSchemaVersion = "2";

        private readonly string _dataRoot;
        private readonly string _sessionsRoot;
        private readonly DbContextOptions<SessionCatalogContext> _databaseOptions;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private bool _schemaReady;

        public SessionCatalogService(IOptions<MochiConfig> config)
        {
            _dataRoot = Path.GetFullPath(config.Value.DataRoot);
            _sessionsRoot = Path.Combine(_dataRoot, "sessions");
            var databasePath = Path.Combine(_dataRoot, "sessions.db");
            var connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                DefaultTimeout = 15,
                // Catalog operations are short and infrequent. Avoid keeping the
                // database file open through connection pooling after a backend stops.
                Pooling = false
            }.ToString();
            _databaseOptions = new DbContextOptionsBuilder<SessionCatalogContext>()
                .UseSqlite(connectionString)
                .Options;
        }

        /// <summary>
        /// Registers the metadata owned by the current backend's locked session.
        /// </summary>
        public Task UpsertSessionAsync(SessionMetadata metadata, CancellationToken cancellationToken = default)
        {
            return ExecuteInTransactionAsync(async database =>
            {
                var entry = await database.Sessions.FindAsync([metadata.SessionId], cancellationToken);
                if (entry is null)
                {
                    database.Sessions.Add(metadata);
                }
                else
                {
                    entry.SummaryName = metadata.SummaryName;
                    entry.Workspace = metadata.Workspace;
                    entry.CreatedAt = metadata.CreatedAt;
                }
            }, cancellationToken);
        }

        /// <summary>
        /// Reads a session's metadata directly from disk without opening or locking
        /// the session.
        /// </summary>
        public Task<SessionMetadata> GetSessionMetadataAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            var path = Path.Combine(_sessionsRoot, sessionId, SessionMetadataFile.FileName);
            return SessionMetadataFile.ReadAsync(path, sessionId, cancellationToken);
        }

        public Task UpdateSummaryAsync(string sessionId, string summaryName,
            CancellationToken cancellationToken = default)
        {
            return ExecuteInTransactionAsync(async database =>
            {
                var entry = await database.Sessions.FindAsync([sessionId], cancellationToken);
                if (entry is null)
                {
                    database.Sessions.Add(new SessionMetadata
                    {
                        SessionId = sessionId,
                        SummaryName = summaryName,
                        CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                    });
                }
                else
                {
                    entry.SummaryName = summaryName;
                }
            }, cancellationToken);
        }

        /// <summary>
        /// Lists sessions with the most recently created first. A non-empty search
        /// is matched against the summary name using a case-insensitive substring search.
        /// </summary>
        public async Task<List<SessionMetadata>> QuerySessionsAsync(string? search = null,
            CancellationToken cancellationToken = default)
        {
            await ReconcileFromDiskAsync(cancellationToken);
            return await ExecuteAsync(async database =>
            {
                var query = database.Sessions.AsNoTracking();
                if (search is not null)
                {
                    var pattern = $"%{EscapeLike(search)}%";
                    query = query.Where(x =>
                        EF.Functions.Like(x.SummaryName, pattern, "\\"));
                }
                return await query
                    .OrderByDescending(x => x.CreatedAt)
                    .ThenBy(x => x.SessionId)
                    .ToListAsync(cancellationToken);
            }, cancellationToken);
        }

        private static string EscapeLike(string value)
        {
            return value
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");
        }

        private async Task ReconcileFromDiskAsync(CancellationToken cancellationToken)
        {
            if (!Directory.Exists(_sessionsRoot))
            {
                return;
            }

            var metadataOnDisk = new List<SessionMetadata>();
            foreach (var directory in Directory.EnumerateDirectories(_sessionsRoot))
            {
                var sessionId = Path.GetFileName(directory);
                var path = Path.Combine(directory, SessionMetadataFile.FileName);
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
                        CreatedAt = new DateTimeOffset(
                            Directory.GetCreationTimeUtc(directory)).ToUnixTimeMilliseconds()
                    };
                }
                metadataOnDisk.Add(metadata);
            }

            if (metadataOnDisk.Count == 0)
            {
                return;
            }

            await ExecuteInTransactionAsync(async database =>
            {
                foreach (var metadata in metadataOnDisk)
                {
                    var entry = await database.Sessions.FindAsync([metadata.SessionId], cancellationToken);
                    if (entry is null)
                    {
                        database.Sessions.Add(metadata);
                    }
                    // Fill gaps only. A stale directory scan must never replace a
                    // newer value already committed by the session's owner.
                    else
                    {
                        if (entry.SummaryName.Length == 0 && metadata.SummaryName.Length > 0)
                        {
                            entry.SummaryName = metadata.SummaryName;
                        }
                        if (entry.Workspace.Length == 0 && metadata.Workspace.Length > 0)
                        {
                            entry.Workspace = metadata.Workspace;
                        }
                    }
                }
            }, cancellationToken);
        }

        private Task ExecuteInTransactionAsync(Func<SessionCatalogContext, Task> action,
            CancellationToken cancellationToken)
        {
            return ExecuteAsync(async database =>
            {
                await using var transaction =
                    await database.Database.BeginTransactionAsync(cancellationToken);
                await action(database);
                await database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }, cancellationToken);
        }

        private async Task ExecuteAsync(Func<SessionCatalogContext, Task> action,
            CancellationToken cancellationToken)
        {
            await ExecuteAsync(async database =>
            {
                await action(database);
                return true;
            }, cancellationToken);
        }

        private async Task<T> ExecuteAsync<T>(Func<SessionCatalogContext, Task<T>> action,
            CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                Directory.CreateDirectory(_dataRoot);
                if (!_schemaReady)
                {
                    RebuildCatalogIfSchemaChanged();
                }
                await using var database = new SessionCatalogContext(_databaseOptions);
                if (!_schemaReady)
                {
                    await database.Database.EnsureCreatedAsync(cancellationToken);
                    _schemaReady = true;
                }
                return await action(database);
            }
            finally
            {
                _gate.Release();
            }
        }

        private void RebuildCatalogIfSchemaChanged()
        {
            var databasePath = Path.Combine(_dataRoot, "sessions.db");
            var versionPath = databasePath + ".schema";
            if (File.Exists(versionPath) &&
                File.ReadAllText(versionPath) == CatalogSchemaVersion)
            {
                return;
            }

            File.Delete(databasePath);
            File.Delete(databasePath + "-journal");
            File.Delete(databasePath + "-wal");
            File.Delete(databasePath + "-shm");
            File.WriteAllText(versionPath, CatalogSchemaVersion);
        }
    }
}
