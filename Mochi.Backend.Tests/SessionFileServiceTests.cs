using Microsoft.Extensions.Options;
using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Tests;

public sealed class SessionFileServiceTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private SessionFileService CreateService()
    {
        return new(Options.Create(new MochiConfig { DataRoot = _workspace.DataRoot }));
    }

    [Fact]
    public void SecondScopeCannotAcquireSessionUntilFirstReleases()
    {
        var id = Guid.NewGuid().ToString("N");
        using var first = CreateService();
        using var second = CreateService();
        first.SetId(id);

        Assert.ThrowsAny<IOException>(() => second.SetId(id));
        Assert.Equal("", second.SessionId);

        first.Dispose();

        second.SetId(id);
        Assert.Equal(id, second.SessionId);
    }

    [Fact]
    public void DifferentSessionsCanBeLockedAtTheSameTime()
    {
        using var first = CreateService();
        using var second = CreateService();
        var firstId = Guid.NewGuid().ToString("N");
        var secondId = Guid.NewGuid().ToString("N");

        first.SetId(firstId);
        second.SetId(secondId);

        Assert.Equal(firstId, first.SessionId);
        Assert.Equal(secondId, second.SessionId);
    }

    [Fact]
    public void ReopeningTheSameSessionInOneScopeDoesNotReleaseItsLock()
    {
        var id = Guid.NewGuid().ToString("N");
        using var owner = CreateService();
        using var contender = CreateService();

        owner.SetId(id);
        owner.SetId(id.ToUpperInvariant());

        Assert.ThrowsAny<IOException>(() => contender.SetId(id));
    }

    [Fact]
    public void AScopeCannotSwitchToAnotherSession()
    {
        var originalId = Guid.NewGuid().ToString("N");
        var otherId = Guid.NewGuid().ToString("N");
        using var owner = CreateService();
        using var contender = CreateService();
        owner.SetId(originalId);

        Assert.Throws<InvalidOperationException>(() => owner.SetId(otherId));
        Assert.ThrowsAny<IOException>(() => contender.SetId(originalId));

        owner.Dispose();
        contender.SetId(originalId);
        Assert.Equal(originalId, contender.SessionId);
    }

    [Fact]
    public void DisposeIsIdempotentAndReleasesTheLock()
    {
        var id = Guid.NewGuid().ToString("N");
        var owner = CreateService();
        using var nextOwner = CreateService();
        owner.SetId(id);

        owner.Dispose();
        owner.Dispose();

        nextOwner.SetId(id);
        Assert.Equal(id, nextOwner.SessionId);
        Assert.True(File.Exists(Path.Combine(_workspace.DataRoot, "sessions", id, SessionLock.FileName)));
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
