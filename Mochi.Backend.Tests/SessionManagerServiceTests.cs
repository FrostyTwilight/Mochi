using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Data;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;

namespace Mochi.Backend.Tests;

public sealed class SessionManagerServiceTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<BackendConfig>(config => config.DataRoot = _workspace.DataRoot);
        services.AddSingleton<AppGlobalContext>();
        var output = new TestEventOutput();
        services.AddSingleton(output);
        services.AddSingleton(output.Output);
        services.AddSingleton<GlobalEventService>();
        services.AddSingleton<BackendStateService>();
        services.AddSingleton<SessionCatalogService>();
        services.AddSingleton<SessionManagerService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task FailedOpenReleasesThePreviousSessionAndDetachesTheManager()
    {
        await using var firstProvider = CreateProvider();
        await using var secondProvider = CreateProvider();
        var first = firstProvider.GetRequiredService<SessionManagerService>();
        var second = secondProvider.GetRequiredService<SessionManagerService>();
        var firstEvents = firstProvider.GetRequiredService<TestEventOutput>();
        var cancellationToken = TestContext.Current.CancellationToken;
        var firstSession = await first.CreateSessionAsync(cancellationToken);
        Assert.True(firstEvents.TryDequeue(out var loaded));
        Assert.Equal(GlobalEvent.EventKind.SessionLoaded, loaded.Kind);
        Assert.Equal(firstSession, loaded.SessionId);
        var secondSession = await second.CreateSessionAsync(cancellationToken);

        await Assert.ThrowsAnyAsync<IOException>(
            () => first.OpenSessionAsync(secondSession, cancellationToken));
        Assert.True(firstEvents.TryDequeue(out var loadFailed));
        Assert.Equal(GlobalEvent.EventKind.SessionLoadFailed, loadFailed.Kind);
        Assert.Equal(secondSession, loadFailed.SessionId);
        Assert.Equal(typeof(IOException).FullName, loadFailed.Error!.Type);

        // The failed OpenSession closed firstSession and left no partially opened scope.
        await second.OpenSessionAsync(firstSession, cancellationToken);
        await first.OpenSessionAsync(secondSession, cancellationToken);
    }

    [Fact]
    public async Task DisposingTheProviderReleasesTheActiveSession()
    {
        var firstProvider = CreateProvider();
        await using var secondProvider = CreateProvider();
        var first = firstProvider.GetRequiredService<SessionManagerService>();
        var second = secondProvider.GetRequiredService<SessionManagerService>();
        var cancellationToken = TestContext.Current.CancellationToken;
        var sessionId = await first.CreateSessionAsync(cancellationToken);

        await firstProvider.DisposeAsync();
        await second.OpenSessionAsync(sessionId, cancellationToken);
    }

    [Fact]
    public async Task OpeningTheCurrentSessionAgainIsANoOpEvenWhenHot()
    {
        await using var provider = CreateProvider();
        var manager = provider.GetRequiredService<SessionManagerService>();
        var state = provider.GetRequiredService<BackendStateService>();
        var events = provider.GetRequiredService<TestEventOutput>();
        var cancellationToken = TestContext.Current.CancellationToken;
        var sessionId = await manager.CreateSessionAsync(cancellationToken);
        Assert.True(events.TryDequeue(out var loaded));
        Assert.Equal(GlobalEvent.EventKind.SessionLoaded, loaded.Kind);

        state.MarkHot();

        await manager.OpenSessionAsync(sessionId, cancellationToken);
        Assert.False(events.TryDequeue(out _));
        Assert.True(state.IsHot);
        Assert.Equal(sessionId, manager.GetStatus().SessionId);
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
