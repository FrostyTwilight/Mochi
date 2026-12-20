using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Data;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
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
        services.Configure<MochiConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<AppGlobalContext>();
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
        Assert.True(metadata.CreatedAt > 0);

        var sessions = await manager.QuerySessionsAsync(cancellationToken: cancellationToken);
        var session = Assert.Single(sessions);
        Assert.Equal(sessionId, session.SessionId);
        Assert.Equal("", session.SummaryName);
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

        var matches = await manager.QuerySessionsAsync("  GARDEN ",
            cancellationToken);
        Assert.Equal(
            [gardenNotes.SessionId, gardenPlanning.SessionId],
            matches.Select(x => x.SessionId));

        var noMatches = await manager.QuerySessionsAsync("cooking", cancellationToken);
        Assert.Empty(noMatches);

        await using var reopenedProvider = CreateProvider();
        var reopenedManager = reopenedProvider.GetRequiredService<SessionManagerService>();
        var persisted = await reopenedManager.QuerySessionsAsync("plans", cancellationToken);
        Assert.Equal(travelPlans.SessionId, Assert.Single(persisted).SessionId);
    }

    [Fact]
    public async Task MissingCatalogIsRebuiltFromMetadataFiles()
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
        var sessions = await rebuiltManager.QuerySessionsAsync("garden", cancellationToken);
        var session = Assert.Single(sessions);
        Assert.Equal(sessionId, session.SessionId);
        Assert.Equal("Garden planning", session.SummaryName);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
