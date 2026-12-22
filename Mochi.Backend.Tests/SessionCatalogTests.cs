using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Data;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class SessionCatalogTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<BackendConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<AppGlobalContext>();
        services.AddSingleton<BackendOutputService>();
        services.AddSingleton<GlobalEventService>();
        services.AddSingleton<BackendStateService>();
        services.AddSingleton<SessionCatalogService>();
        services.AddSingleton<SessionManagerService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        services.AddScoped<SessionMessageManagerService>();
        return services.BuildServiceProvider();
    }

    private string GetMetadataPath(string sessionId)
    {
        return Path.Combine(_workspace.DataRoot, "sessions", sessionId,
            SessionMetadataFile.FileName);
    }

    private async Task WriteMetadataAsync(string sessionId, string json,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.Combine(
            _workspace.DataRoot, "sessions", sessionId));
        await File.WriteAllTextAsync(GetMetadataPath(sessionId), json, cancellationToken);
    }

    private async Task<SessionMetadata> ReadMetadataAsync(string sessionId)
    {
        return JsonSerializer.Deserialize<SessionMetadata>(
            await File.ReadAllTextAsync(GetMetadataPath(sessionId),
                TestContext.Current.CancellationToken))
            ?? throw new InvalidOperationException("metadata.json was empty.");
    }

    [Fact]
    public async Task CreateSessionWritesMetadataAndRegistersItInTheCatalog()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var manager = provider.GetRequiredService<SessionManagerService>();

        var sessionId = await manager.CreateSessionAsync(cancellationToken);

        Assert.True(File.Exists(GetMetadataPath(sessionId)));
        var metadata = await ReadMetadataAsync(sessionId);
        Assert.Equal(sessionId, metadata.SessionId);
        Assert.Equal("", metadata.Parent);
        Assert.Equal("", metadata.SummaryName);
        Assert.Equal("", metadata.Workspace);
        Assert.True(metadata.CreatedAt > 0);
        Assert.False(metadata.IsInvalid);

        var sessions = await manager.QuerySessionsAsync(cancellationToken: cancellationToken);
        var session = Assert.Single(sessions);
        Assert.Equal(sessionId, session.SessionId);
        Assert.Equal("", session.SummaryName);
        Assert.Equal("", session.Workspace);
        Assert.False(session.IsInvalid);
    }

    [Fact]
    public async Task ExistingMetadataSummaryIsLoadedWhenSessionIsReopened()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var provider = CreateProvider();
        var sessionId = await provider.GetRequiredService<SessionManagerService>()
            .CreateSessionAsync(cancellationToken);
        await provider.DisposeAsync();

        var metadata = await ReadMetadataAsync(sessionId);
        metadata.SummaryName = "Existing title";
        await File.WriteAllTextAsync(GetMetadataPath(sessionId),
            JsonSerializer.Serialize(metadata), cancellationToken);

        await using var reopenedProvider = CreateProvider();
        var reopenedManager = reopenedProvider.GetRequiredService<SessionManagerService>();
        await reopenedManager.OpenSessionAsync(sessionId, cancellationToken);
        var session = Assert.Single(
            await reopenedManager.QuerySessionsAsync(cancellationToken: cancellationToken));
        Assert.Equal("Existing title", session.SummaryName);
    }

    [Fact]
    public async Task WorkspaceIsWritableForTheOpenSessionAndReadableWithoutOpening()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var ownerProvider = CreateProvider();
        await using var readerProvider = CreateProvider();
        var owner = ownerProvider.GetRequiredService<SessionManagerService>();
        var reader = readerProvider.GetRequiredService<SessionManagerService>();
        var sessionId = await owner.CreateSessionAsync(cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.GetMetadataAsync(cancellationToken));

        var metadata = await owner.GetMetadataAsync(cancellationToken);
        metadata.SummaryName = "Garden planning";
        metadata.Workspace = "/workspaces/garden";
        var updated = await owner.SetMetadataAsync(metadata, cancellationToken);
        Assert.Equal(sessionId, updated.SessionId);
        Assert.Equal("Garden planning", updated.SummaryName);
        Assert.Equal("/workspaces/garden", updated.Workspace);
        var persisted = await ReadMetadataAsync(sessionId);
        Assert.Equal("Garden planning", persisted.SummaryName);
        Assert.Equal("/workspaces/garden", persisted.Workspace);
        var queried = Assert.Single(await owner.QuerySessionsAsync(
            "garden", cancellationToken));
        Assert.Equal("Garden planning", queried.SummaryName);
        Assert.Equal("/workspaces/garden", queried.Workspace);

        var read = await reader.GetSessionMetadataAsync(sessionId, cancellationToken);
        Assert.Equal(sessionId, read.SessionId);
        Assert.Equal("/workspaces/garden", read.Workspace);

        // Reading another session's metadata neither opens it nor takes its lock.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.GetMetadataAsync(cancellationToken));
        await Assert.ThrowsAnyAsync<IOException>(
            () => reader.OpenSessionAsync(sessionId, cancellationToken));
    }

    [Fact]
    public async Task QuerySessionsReadsCatalogInsteadOfChangedMetadataOnDisk()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var provider = CreateProvider();
        var sessionId = await provider.GetRequiredService<SessionManagerService>()
            .CreateSessionAsync(cancellationToken);
        await provider.DisposeAsync();

        var metadata = await ReadMetadataAsync(sessionId);
        metadata.SummaryName = "Garden planning";
        metadata.Workspace = "/workspaces/garden";
        await File.WriteAllTextAsync(GetMetadataPath(sessionId),
            JsonSerializer.Serialize(metadata), cancellationToken);

        await using var reopenedProvider = CreateProvider();
        var manager = reopenedProvider.GetRequiredService<SessionManagerService>();
        var session = Assert.Single(
            await manager.QuerySessionsAsync(cancellationToken: cancellationToken));
        Assert.Equal("", session.SummaryName);
        Assert.Equal("", session.Workspace);

        await manager.OpenSessionAsync(sessionId, cancellationToken);
        var refreshed = Assert.Single(await manager.QuerySessionsAsync(
            cancellationToken: cancellationToken));
        Assert.Equal("Garden planning", refreshed.SummaryName);
        Assert.Equal("/workspaces/garden", refreshed.Workspace);
    }

    [Fact]
    public async Task OutdatedCatalogSchemaIsRebuiltFromMetadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var provider = CreateProvider();
        var manager = provider.GetRequiredService<SessionManagerService>();
        var sessionId = await manager.CreateSessionAsync(cancellationToken);
        var metadata = await manager.GetMetadataAsync(cancellationToken);
        metadata.Workspace = "/workspaces/garden";
        await manager.SetMetadataAsync(metadata, cancellationToken);
        await provider.DisposeAsync();

        await File.WriteAllTextAsync(
            Path.Combine(_workspace.DataRoot, "sessions.db.schema"), "1", cancellationToken);

        await using var rebuiltProvider = CreateProvider();
        var reopenedManager = rebuiltProvider.GetRequiredService<SessionManagerService>();
        var session = Assert.Single(
            await reopenedManager.QuerySessionsAsync(cancellationToken: cancellationToken));
        Assert.Equal(sessionId, session.SessionId);
        Assert.Equal("/workspaces/garden", session.Workspace);

        await reopenedManager.OpenSessionAsync(sessionId, cancellationToken);
        Assert.Equal(sessionId, Assert.Single(await reopenedManager.QuerySessionsAsync(
            cancellationToken: cancellationToken)).SessionId);
    }

    [Fact]
    public async Task OutdatedCatalogSchemaRebuildsWhileProviderIsRunning()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var manager = provider.GetRequiredService<SessionManagerService>();
        var sessionId = await manager.CreateSessionAsync(cancellationToken);

        // Another backend may replace the catalog after this provider has started.
        await File.WriteAllTextAsync(
            Path.Combine(_workspace.DataRoot, "sessions.db.schema"), "1", cancellationToken);

        var rebuilt = Assert.Single(await manager.QuerySessionsAsync(
            cancellationToken: cancellationToken));
        Assert.Equal(sessionId, rebuilt.SessionId);

        await manager.OpenSessionAsync(sessionId, cancellationToken);
        Assert.Equal(sessionId, Assert.Single(
            await manager.QuerySessionsAsync(cancellationToken: cancellationToken)).SessionId);
    }

    [Fact]
    public async Task QuerySessionsListsNewestFirstAndSearchesNames()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var catalog = provider.GetRequiredService<SessionCatalogService>();
        var manager = provider.GetRequiredService<SessionManagerService>();
        var gardenPlanning = new SessionMetadata
        {
            SessionId = Guid.NewGuid().ToString("N"),
            SummaryName = "Garden planning",
            CreatedAt = 1_000
        };
        var travelPlans = new SessionMetadata
        {
            SessionId = Guid.NewGuid().ToString("N"),
            SummaryName = "Travel plans",
            CreatedAt = 3_000
        };
        var gardenNotes = new SessionMetadata
        {
            SessionId = Guid.NewGuid().ToString("N"),
            SummaryName = "Garden notes",
            CreatedAt = 2_000
        };
        await catalog.UpsertSessionAsync(gardenPlanning, cancellationToken);
        await catalog.UpsertSessionAsync(travelPlans, cancellationToken);
        await catalog.UpsertSessionAsync(gardenNotes, cancellationToken);

        var all = await manager.QuerySessionsAsync(cancellationToken: cancellationToken);
        Assert.Equal(
            [travelPlans.SessionId, gardenNotes.SessionId, gardenPlanning.SessionId],
            all.Select(x => x.SessionId));

        var matches = await manager.QuerySessionsAsync("GARDEN", cancellationToken);
        Assert.Equal(
            [gardenNotes.SessionId, gardenPlanning.SessionId],
            matches.Select(x => x.SessionId));

        var literalWildcard = new SessionMetadata
        {
            SessionId = Guid.NewGuid().ToString("N"),
            SummaryName = "100%_complete",
            CreatedAt = 4_000
        };
        await catalog.UpsertSessionAsync(literalWildcard, cancellationToken);
        Assert.Equal(literalWildcard.SessionId,
            Assert.Single(await manager.QuerySessionsAsync("%", cancellationToken)).SessionId);
        Assert.Equal(literalWildcard.SessionId,
            Assert.Single(await manager.QuerySessionsAsync("_", cancellationToken)).SessionId);

        var unicodeSummary = new SessionMetadata
        {
            SessionId = Guid.NewGuid().ToString("N"),
            SummaryName = "Café planning",
            CreatedAt = 5_000
        };
        await catalog.UpsertSessionAsync(unicodeSummary, cancellationToken);
        Assert.Equal(unicodeSummary.SessionId,
            Assert.Single(await manager.QuerySessionsAsync("CAFÉ", cancellationToken)).SessionId);

        var noMatches = await manager.QuerySessionsAsync("cooking", cancellationToken);
        Assert.Empty(noMatches);

        await using var reopenedProvider = CreateProvider();
        var reopenedManager = reopenedProvider.GetRequiredService<SessionManagerService>();
        var persisted = await reopenedManager.QuerySessionsAsync("plans", cancellationToken);
        Assert.Equal(travelPlans.SessionId, Assert.Single(persisted).SessionId);
    }

    [Fact]
    public async Task QuerySessionsOrdersUsingCreatedAtIndex()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var manager = provider.GetRequiredService<SessionManagerService>();
        await manager.QuerySessionsAsync(cancellationToken: cancellationToken);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(_workspace.DataRoot, "sessions.db"),
            Pooling = false
        }.ToString();
        await using var connection = new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText =
            "EXPLAIN QUERY PLAN SELECT * FROM Sessions " +
            "ORDER BY CreatedAt DESC, SessionId";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        var plan = new List<string>();
        while (await reader.ReadAsync(cancellationToken))
        {
            plan.Add(reader.GetString(3));
        }

        Assert.Contains(plan, step =>
            step.Contains("IX_Sessions_CreatedAt_SessionId", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, step =>
            step.Contains("TEMP B-TREE", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MissingCatalogIsRebuiltFromMetadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var provider = CreateProvider();
        var manager = provider.GetRequiredService<SessionManagerService>();
        var sessionId = await manager.CreateSessionAsync(cancellationToken);
        await provider.DisposeAsync();

        var metadata = await ReadMetadataAsync(sessionId);
        metadata.SummaryName = "Garden planning";
        await File.WriteAllTextAsync(GetMetadataPath(sessionId),
            JsonSerializer.Serialize(metadata), cancellationToken);
        File.Delete(Path.Combine(_workspace.DataRoot, "sessions.db"));

        await using var rebuiltProvider = CreateProvider();
        var rebuiltManager = rebuiltProvider.GetRequiredService<SessionManagerService>();
        var session = Assert.Single(
            await rebuiltManager.QuerySessionsAsync("garden", cancellationToken));
        Assert.Equal(sessionId, session.SessionId);
        Assert.Equal("Garden planning", session.SummaryName);
    }

    [Fact]
    public async Task CatalogRebuildSkipsInvalidSessionIdsAndMetadata()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var provider = CreateProvider();
        var manager = provider.GetRequiredService<SessionManagerService>();
        var validId = await manager.CreateSessionAsync(cancellationToken);
        var validMetadata = await manager.GetMetadataAsync(cancellationToken);
        validMetadata.SummaryName = "Valid session";
        await manager.SetMetadataAsync(validMetadata, cancellationToken);
        await provider.DisposeAsync();

        await WriteMetadataAsync("not-a-session-id",
            JsonSerializer.Serialize(new SessionMetadata
            {
                SessionId = "not-a-session-id",
                SummaryName = "Invalid id",
                CreatedAt = 1_000
            }), cancellationToken);

        var invalidJsonId = Guid.NewGuid().ToString("N");
        await WriteMetadataAsync(invalidJsonId, "{ not valid json", cancellationToken);

        var mismatchedId = Guid.NewGuid().ToString("N");
        await WriteMetadataAsync(mismatchedId,
            JsonSerializer.Serialize(new SessionMetadata
            {
                SessionId = Guid.NewGuid().ToString("N"),
                SummaryName = "Mismatched id",
                CreatedAt = 1_000
            }), cancellationToken);

        var nullSummaryId = Guid.NewGuid().ToString("N");
        await WriteMetadataAsync(nullSummaryId,
            JsonSerializer.Serialize(new SessionMetadata
            {
                SessionId = nullSummaryId,
                SummaryName = null!,
                CreatedAt = 1_000
            }), cancellationToken);

        var zeroCreatedAtId = Guid.NewGuid().ToString("N");
        await WriteMetadataAsync(zeroCreatedAtId,
            JsonSerializer.Serialize(new SessionMetadata
            {
                SessionId = zeroCreatedAtId,
                SummaryName = "No creation time"
            }), cancellationToken);

        Directory.CreateDirectory(Path.Combine(
            _workspace.DataRoot, "sessions", Guid.NewGuid().ToString("N")));

        await File.WriteAllTextAsync(
            Path.Combine(_workspace.DataRoot, "sessions.db.schema"), "1", cancellationToken);

        await using var rebuiltProvider = CreateProvider();
        var sessions = await rebuiltProvider
            .GetRequiredService<SessionManagerService>()
            .QuerySessionsAsync(cancellationToken: cancellationToken);

        var session = Assert.Single(sessions);
        Assert.Equal(validId, session.SessionId);
        Assert.Equal("Valid session", session.SummaryName);
    }

    [Fact]
    public void CatalogLockRetriesOnlyForContentionErrors()
    {
        Assert.True(SessionCatalogService.IsLockContention(
            new IOException("sharing violation", unchecked((int)0x80070020))));
        Assert.True(SessionCatalogService.IsLockContention(
            new IOException("lock violation", unchecked((int)0x80070021))));
        Assert.False(SessionCatalogService.IsLockContention(
            new IOException("disk full", unchecked((int)0x80070070))));
        Assert.False(SessionCatalogService.IsLockContention(
            new IOException("access denied", unchecked((int)0x80070005))));
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
