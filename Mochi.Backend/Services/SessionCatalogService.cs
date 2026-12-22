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
    /// when sessions are created, opened, or their metadata is updated, and rebuilt
    /// from every metadata.json when the catalog is missing or its schema changes.
    /// </summary>
    internal sealed class SessionCatalogService
    {
        // The catalog is derived from metadata.json, so a schema change discards it
        // and rebuilds it from every metadata.json on disk.
        private const string CatalogSchemaVersion = "6";
        private const int ErrorSharingViolation = unchecked((int)0x80070020);
        private const int ErrorLockViolation = unchecked((int)0x80070021);

        private readonly string _dataRoot;
        private readonly string _sessionsRoot;
        private readonly DbContextOptions<SessionCatalogContext> _databaseOptions;
        private readonly SemaphoreSlim _gate = new(1, 1);

        public SessionCatalogService(IOptions<BackendConfig> config)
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
                    entry.Parent = metadata.Parent;
                    entry.SummaryName = metadata.SummaryName;
                    entry.Workspace = metadata.Workspace;
                    entry.CreatedAt = metadata.CreatedAt;
                    entry.IsInvalid = metadata.IsInvalid;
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

        public Task DeleteSessionAsync(string sessionId,
            CancellationToken cancellationToken = default)
        {
            return ExecuteInTransactionAsync(async database =>
            {
                var entry = await database.Sessions.FindAsync(
                    [sessionId], cancellationToken);
                if (entry is not null)
                {
                    database.Sessions.Remove(entry);
                }
            }, cancellationToken);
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
            return await ExecuteAsync(async database =>
            {
                var query = database.Sessions.AsNoTracking();
                if (search is not null)
                {
                    query = query.Where(x => SessionCatalogContext.ContainsIgnoreCase(
                        x.SummaryName, search));
                }
                return await query
                    .OrderByDescending(x => x.CreatedAt)
                    .ThenBy(x => x.SessionId)
                    .ToListAsync(cancellationToken);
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
                // A schema rebuild deletes the database file, so every operation has to
                // hold the cross-process lock. SQLite alone cannot prevent another
                // process from replacing the file while this process is using it.
                await using var catalogLock = await AcquireCatalogLockAsync(cancellationToken);
                await EnsureSchemaAsync(cancellationToken);
                await using var database = new SessionCatalogContext(_databaseOptions);
                if (database.Database.GetDbConnection() is SqliteConnection connection)
                {
                    connection.CreateFunction("mochi_contains_ignore_case",
                        (string? value, string? search) =>
                            value is not null && search is not null &&
                            value.Contains(search, StringComparison.OrdinalIgnoreCase),
                        isDeterministic: true);
                }
                return await action(database);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<FileStream> AcquireCatalogLockAsync(
            CancellationToken cancellationToken)
        {
            var path = Path.Combine(_dataRoot, "sessions.db.init.lock");
            while (true)
            {
                try
                {
                    return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                        FileShare.None, bufferSize: 1, FileOptions.None);
                }
                catch (IOException exception) when (IsLockContention(exception))
                {
                    await Task.Delay(10, cancellationToken);
                }
            }
        }

        internal static bool IsLockContention(IOException exception)
        {
            return exception.HResult is ErrorSharingViolation or ErrorLockViolation;
        }

        private async Task EnsureSchemaAsync(CancellationToken cancellationToken)
        {
            var databasePath = Path.Combine(_dataRoot, "sessions.db");
            var versionPath = databasePath + ".schema";
            var rebuild = !File.Exists(databasePath) ||
                !File.Exists(versionPath) ||
                File.ReadAllText(versionPath) != CatalogSchemaVersion;
            if (rebuild)
            {
                File.Delete(databasePath);
                File.Delete(databasePath + "-journal");
                File.Delete(databasePath + "-wal");
                File.Delete(databasePath + "-shm");
            }

            await using var database = new SessionCatalogContext(_databaseOptions);
            await database.Database.EnsureCreatedAsync(cancellationToken);
            if (rebuild)
            {
                await LoadMetadataAsync(database, cancellationToken);
                // The version is written last so an interrupted rebuild is retried
                // instead of leaving an incomplete catalog that looks current.
                File.WriteAllText(versionPath, CatalogSchemaVersion);
            }
        }

        private async Task LoadMetadataAsync(SessionCatalogContext database,
            CancellationToken cancellationToken)
        {
            if (!Directory.Exists(_sessionsRoot))
            {
                return;
            }

            foreach (var directory in Directory.EnumerateDirectories(_sessionsRoot))
            {
                var path = Path.Combine(directory, SessionMetadataFile.FileName);
                if (!File.Exists(path))
                {
                    continue;
                }

                var sessionId = Path.GetFileName(directory);
                if (!IsSessionId(sessionId))
                {
                    continue;
                }

                var metadata = await SessionMetadataFile.TryReadCatalogEntryAsync(
                    path, sessionId, cancellationToken);
                if (metadata is not null)
                {
                    database.Sessions.Add(metadata);
                }
            }

            await database.SaveChangesAsync(cancellationToken);
        }

        private static bool IsSessionId(string value)
        {
            return Guid.TryParseExact(value, "N", out var sessionId) &&
                sessionId.ToString("N") == value;
        }
    }
}
