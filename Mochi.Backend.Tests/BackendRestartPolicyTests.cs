using Mochi.Cli;

namespace Mochi.Backend.Tests;

public sealed class BackendRestartPolicyTests
{
    [Fact]
    public void StopsRestartingAfterRepeatedPassiveExitsInAShortWindow()
    {
        var policy = new BackendRestartPolicy();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(policy.DecideRestart(now));
        Assert.True(policy.DecideRestart(now.AddSeconds(1)));
        Assert.False(policy.DecideRestart(now.AddSeconds(2)));
    }

    [Fact]
    public void AUserCommandAllowsARestartAndResetsThePassiveExitCount()
    {
        var policy = new BackendRestartPolicy();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(policy.DecideRestart(now));
        Assert.True(policy.DecideRestart(now.AddSeconds(1)));
        policy.RecordUserCommand();
        Assert.True(policy.DecideRestart(now.AddSeconds(2)));
        Assert.True(policy.DecideRestart(now.AddSeconds(3)));
        Assert.True(policy.DecideRestart(now.AddSeconds(4)));
        Assert.False(policy.DecideRestart(now.AddSeconds(5)));
    }

    [Fact]
    public void PassiveExitsOutsideTheWindowDoNotAccumulate()
    {
        var policy = new BackendRestartPolicy();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(policy.DecideRestart(now));
        Assert.True(policy.DecideRestart(now.AddSeconds(11)));
        Assert.True(policy.DecideRestart(now.AddSeconds(12)));
        Assert.False(policy.DecideRestart(now.AddSeconds(13)));
    }

    [Fact]
    public void AUserCommandAfterSuppressionAllowsRestartingAgain()
    {
        var policy = new BackendRestartPolicy();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        Assert.True(policy.DecideRestart(now));
        Assert.True(policy.DecideRestart(now.AddSeconds(1)));
        Assert.False(policy.DecideRestart(now.AddSeconds(2)));
        policy.RecordUserCommand();
        Assert.True(policy.DecideRestart(now.AddSeconds(3)));
    }
}
