using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Mochi.Backend.Models.Databases;
using Mochi.Backend.Services.Scoped.Sessions;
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
        private const string CreateTableSql = """
            CREATE TABLE IF NOT EXISTS "Sessions" (
                "SessionId" TEXT NOT NULL CONSTRAINT "PK_Sessions" PRIMARY KEY,
                "SummaryName" TEXT NOT NULL,
                "CreatedAt" INTEGER NOT NULL
            );
            """;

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
            return ExecuteAsync(async database =>
            {
                await using var transaction =
                    await database.Database.BeginTransactionAsync(cancellationToken);
                var summaryName = metadata.SummaryName ?? "";
                await database.Database.ExecuteSqlAsync($"""
                    INSERT OR IGNORE INTO "Sessions" ("SessionId", "SummaryName", "CreatedAt")
                    VALUES ({metadata.SessionId}, '', {metadata.CreatedAt});
                    """, cancellationToken);
                await database.Database.ExecuteSqlAsync($"""
                    UPDATE "Sessions"
                    SET "SummaryName" = CASE WHEN {summaryName} <> ''
                            THEN {summaryName} ELSE "SummaryName" END,
                        "CreatedAt" = CASE WHEN {metadata.CreatedAt} > 0
                            THEN {metadata.CreatedAt} ELSE "CreatedAt" END
                    WHERE "SessionId" = {metadata.SessionId};
                    """, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }, cancellationToken);
        }

        public Task UpdateSummaryAsync(string sessionId, string summaryName,
            CancellationToken cancellationToken = default)
        {
            return ExecuteAsync(async database =>
            {
                await using var transaction =
                    await database.Database.BeginTransactionAsync(cancellationToken);
                var createdAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                await database.Database.ExecuteSqlAsync($"""
                    INSERT OR IGNORE INTO "Sessions" ("SessionId", "SummaryName", "CreatedAt")
                    VALUES ({sessionId}, '', {createdAt});
                    """, cancellationToken);
                await database.Database.ExecuteSqlAsync($"""
                    UPDATE "Sessions" SET "SummaryName" = {summaryName}
                    WHERE "SessionId" = {sessionId};
                    """, cancellationToken);
                await transaction.CommitAsync(cancellationToken);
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
            var sessions = await ExecuteAsync(database => database.Sessions
                .AsNoTracking()
                .OrderByDescending(x => x.CreatedAt)
                .ThenBy(x => x.SessionId)
                .ToListAsync(cancellationToken), cancellationToken);

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                sessions = sessions
                    .Where(x => x.SummaryName.Contains(term, StringComparison.OrdinalIgnoreCase))
                    .ToList();
            }
            return sessions;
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
                if (!Guid.TryParseExact(sessionId, "N", out _))
                {
                    continue;
                }

                var path = Path.Combine(directory, SessionMetadataFile.FileName);
                SessionMetadata? metadata = null;
                if (File.Exists(path))
                {
                    metadata = await SessionMetadataFile.ReadAsync(path, sessionId, cancellationToken);
                }

                if (metadata is null)
                {
                    metadata = new SessionMetadata
                    {
                        SessionId = sessionId,
                        SummaryName = "",
                        CreatedAt = new DateTimeOffset(
                            Directory.GetCreationTimeUtc(directory)).ToUnixTimeMilliseconds()
                    };
                }
                if (metadata.CreatedAt <= 0)
                {
                    metadata.CreatedAt = new DateTimeOffset(
                        Directory.GetCreationTimeUtc(directory)).ToUnixTimeMilliseconds();
                }
                metadataOnDisk.Add(metadata);
            }

            if (metadataOnDisk.Count == 0)
            {
                return;
            }

            await ExecuteAsync(async database =>
            {
                await using var transaction =
                    await database.Database.BeginTransactionAsync(cancellationToken);
                foreach (var metadata in metadataOnDisk)
                {
                    var summaryName = metadata.SummaryName ?? "";
                    await database.Database.ExecuteSqlAsync($"""
                        INSERT OR IGNORE INTO "Sessions" ("SessionId", "SummaryName", "CreatedAt")
                        VALUES ({metadata.SessionId}, '', {metadata.CreatedAt});
                        """, cancellationToken);
                    // Fill gaps only. A stale directory scan must never replace a
                    // newer summary already committed by the session's owner.
                    await database.Database.ExecuteSqlAsync($"""
                        UPDATE "Sessions"
                        SET "SummaryName" = CASE WHEN "SummaryName" = '' AND {summaryName} <> ''
                                THEN {summaryName} ELSE "SummaryName" END,
                            "CreatedAt" = CASE WHEN "CreatedAt" <= 0 AND {metadata.CreatedAt} > 0
                                THEN {metadata.CreatedAt} ELSE "CreatedAt" END
                        WHERE "SessionId" = {metadata.SessionId};
                        """, cancellationToken);
                }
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
                await using var database = new SessionCatalogContext(_databaseOptions);
                if (!_schemaReady)
                {
                    await database.Database.ExecuteSqlRawAsync(CreateTableSql, cancellationToken);
                    // The table is shared by every backend process. WAL lets a query
                    // proceed while another backend updates a session summary.
                    await database.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = WAL;",
                        cancellationToken);
                    _schemaReady = true;
                }
                return await action(database);
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
