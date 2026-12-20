using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Data;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Tests;

public sealed class SessionManagerServiceTests : IDisposable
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

    [Fact]
    public async Task FailedOpenReleasesThePreviousSessionAndDetachesTheManager()
    {
        await using var firstProvider = CreateProvider();
        await using var secondProvider = CreateProvider();
        var first = firstProvider.GetRequiredService<SessionManagerService>();
        var second = secondProvider.GetRequiredService<SessionManagerService>();
        var cancellationToken = TestContext.Current.CancellationToken;
        var firstSession = await first.CreateSessionAsync(cancellationToken);
        var secondSession = await second.CreateSessionAsync(cancellationToken);

        await Assert.ThrowsAnyAsync<IOException>(
            () => first.OpenSessionAsync(secondSession, cancellationToken));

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

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
