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
        return services.BuildServiceProvider();
    }

    private string GetMetadataPath(string sessionId)
    {
        return Path.Combine(_workspace.DataRoot, "sessions", sessionId,
            SessionMetadataFile.FileName);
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
    public async Task OutdatedCatalogSchemaIsRecreatedEmptyUntilSessionIsReopened()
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
        Assert.Empty(await reopenedManager.QuerySessionsAsync(
            cancellationToken: cancellationToken));

        await reopenedManager.OpenSessionAsync(sessionId, cancellationToken);
        var session = Assert.Single(
            await reopenedManager.QuerySessionsAsync(cancellationToken: cancellationToken));
        Assert.Equal(sessionId, session.SessionId);
        Assert.Equal("/workspaces/garden", session.Workspace);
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

        Assert.Empty(await manager.QuerySessionsAsync(
            cancellationToken: cancellationToken));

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
    public async Task MissingCatalogIsRecreatedEmptyUntilSessionIsOpened()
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
        Assert.Empty(await rebuiltManager.QuerySessionsAsync(
            cancellationToken: cancellationToken));

        await rebuiltManager.OpenSessionAsync(sessionId, cancellationToken);
        var session = Assert.Single(
            await rebuiltManager.QuerySessionsAsync("garden", cancellationToken));
        Assert.Equal(sessionId, session.SessionId);
        Assert.Equal("Garden planning", session.SummaryName);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
