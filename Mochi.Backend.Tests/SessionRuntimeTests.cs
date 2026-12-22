using Microsoft.Extensions.DependencyInjection;
using Mochi.Client;
using Mochi.Client.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using Mochi.Protocol.Sessions;
using System.Threading.Channels;

namespace Mochi.Backend.Tests;

public sealed class SessionRuntimeTests
{
    static SessionRuntimeTests()
    {
        Environment.SetEnvironmentVariable(
            BackendProtocol.ApiKeyEnvironmentVariable, "sk-test");
    }

    [Fact]
    public void RuntimeDefaultsMatchPoolPolicy()
    {
        var options = new SessionRuntimeOptions();

        Assert.Equal(TimeSpan.FromMinutes(3), options.BackendInactivityTimeout);
        Assert.Equal(8, options.MaxHotBackends);
    }

    [Fact]
    public async Task ServicesResolveRuntimeAndRouteSessionEvents()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Runtime test");
        var profile = CreateProfile(workspace, model.BaseUrl);
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(profile, factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        await using var driver = await runtime.CreateSessionAsync(cancellationToken);

        Assert.Equal(1, factory.Created);
        await driver.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);
        var events = await ReadUntilAsync(driver.Events,
            ev => ev.Kind == GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);

        Assert.Equal(1, model.RequestCount);
        Assert.All(events, ev => Assert.Equal(driver.SessionId, ev.SessionId));
    }

    [Fact]
    public async Task DeleteSessionAsyncStopsTheBoundBackendAndDeletesSessionData()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var profile = CreateProfile(workspace);
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(profile, factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);
        var sessionId = driver.SessionId!;
        await driver.SendAsync<long>(
            "AddUserText", ["delete me"], cancellationToken);
        await driver.DisposeAsync();

        await runtime.DeleteSessionAsync(sessionId, cancellationToken: cancellationToken);

        Assert.False(Directory.Exists(Path.Combine(
            workspace.DataRoot, "sessions", sessionId)));
        await using var cold = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        var sessions = await cold.SendAsync<SessionMetadata[]>(
            "QuerySessions", cancellationToken);
        Assert.DoesNotContain(sessions, x => x.SessionId == sessionId);
    }

    [Fact]
    public async Task ProfilesWithDifferentExplicitApiKeysDoNotShareBackends()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var first = CreateProfile(workspace, apiKey: "sk-one");
        var second = CreateProfile(workspace, apiKey: "sk-two");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(first, factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var firstDriver = await runtime.CreateSessionAsync(cancellationToken);
        await firstDriver.DisposeAsync();

        await using var other = await runtime.CreateSessionAsync(
            second, cancellationToken);

        Assert.Equal(2, factory.Created);
    }

    [Fact]
    public async Task ColdBackendIsReusedByAnotherSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        var firstSessionId = first.SessionId!;
        await first.SendAsync<long>("AddUserText", ["kept cold"], cancellationToken);
        await first.DisposeAsync();

        await using var second = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(1, factory.Created);
        Assert.NotEqual(firstSessionId, second.SessionId);
        await second.DisposeAsync();

        await using var reopened = await runtime.OpenSessionAsync(
            firstSessionId, cancellationToken);
        Assert.Equal(1, factory.Created);
        var status = await reopened.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.Equal(firstSessionId, status.SessionId);
        Assert.False(status.IsHot);
    }

    [Fact]
    public async Task ColdBackendWithAnActiveDriverIsNotReusedForAnotherSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        await first.SendAsync<long>("AddUserText", ["kept cold"], cancellationToken);
        var status = await first.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.False(status.IsHot);

        var second = await runtime.CreateSessionAsync(cancellationToken);

        Assert.Equal(2, factory.Created);
        Assert.NotEqual(first.SessionId!, second.SessionId);
        var firstStatus = await first.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.Equal(first.SessionId!, firstStatus.SessionId);
        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public async Task ColdBackendSlotsKeepOneHotCapableAndOneProhibitedBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        await using var first = await runtime.CreateSessionAsync(cancellationToken);
        await using var second = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.Equal(2, factory.Running);
        Assert.Null(second.SessionId);

        await second.SendAsync<object?>("EnableTool", ["echo"], cancellationToken);
        var secondStatus = await second.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.False(secondStatus.IsHot);

        await first.SendAsync<object?>("StopFrame", [], cancellationToken);
        var firstStatus = await first.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.True(firstStatus.IsHot);

        await first.DisposeAsync();
        await second.DisposeAsync();
        Assert.Equal(2, factory.Created);
        Assert.Equal(2, factory.Running);

        await using var third = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.NotNull(third.SessionId);
    }

    [Fact]
    public async Task NormalCreationDoesNotAutomaticallyProhibitBackends()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        await using var first = await runtime.CreateSessionAsync(cancellationToken);
        await using var second = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(2, factory.Created);

        await first.SendAsync<object?>("StopFrame", [], cancellationToken);
        await second.SendAsync<object?>("StopFrame", [], cancellationToken);
        Assert.True((await first.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken)).IsHot);
        Assert.True((await second.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken)).IsHot);
    }

    [Fact]
    public async Task ProhibitHotCannotBeSentThroughSessionDriver()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        await using var driver = await runtime.CreateSessionAsync(cancellationToken);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => driver.SendAsync<bool>("ProhibitHot", cancellationToken));

        Assert.Contains("OpenColdBackend", exception.Message);
        var status = await driver.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.False(status.IsHot);
    }

    [Fact]
    public async Task OpenColdBackendReturnsUnboundDisallowedBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        await using var driver = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        Assert.Null(driver.SessionId);
        Assert.False((await driver.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken)).IsHot);

        await driver.SendAsync<object?>("EnableTool", ["echo"], cancellationToken);
        Assert.False((await driver.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken)).IsHot);
    }

    [Fact]
    public async Task OpenColdBackendReusesIdleDisallowedBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        await first.DisposeAsync();

        await using var reopened = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        Assert.Equal(1, factory.Created);
        Assert.Null(reopened.SessionId);
        Assert.False((await reopened.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken)).IsHot);
    }

    [Fact]
    public async Task UnboundDriverCanStopItsBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        await using var driver = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        await driver.StopBackendAsync(cancellationToken);

        Assert.Equal(0, factory.Running);
        await using var next = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.Null(next.SessionId);
    }

    [Fact]
    public async Task UnboundDriverCanForceStopItsBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        await using var driver = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        await driver.ForceStopBackendAsync(cancellationToken);

        Assert.Equal(0, factory.Running);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => driver.SendAsync<BackendStatus>(
                "GetBackendStatus", cancellationToken));
    }

    [Fact]
    public async Task DisallowedBackendIsReusedForASession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var cold = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        await cold.DisposeAsync();

        var session = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(1, factory.Created);
        Assert.NotNull(session.SessionId);
        Assert.False((await session.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken)).IsHot);
        await session.SendAsync<object?>("StopFrame", [], cancellationToken);
        Assert.False((await session.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken)).IsHot);
        await session.DisposeAsync();

        await using var reused = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        Assert.Equal(1, factory.Created);
        Assert.Null(reused.SessionId);
    }

    [Fact]
    public async Task EachColdKindKeepsOneIdleBackendPerProfile()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        var second = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        var third = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(3, factory.Created);
        Assert.Equal(3, factory.Running);

        await first.DisposeAsync();
        Assert.Equal(3, factory.Running);
        await third.DisposeAsync();
        Assert.Equal(2, factory.Running);
        await second.DisposeAsync();
        Assert.Equal(2, factory.Running);
    }

    [Fact]
    public async Task MultipleProhibitedColdBackendsAreTrimmedToOneIdleBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        var second = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);

        await first.DisposeAsync();
        await second.DisposeAsync();

        Assert.Equal(2, factory.Created);
        Assert.Equal(1, factory.Running);

        await using var third = await runtime.OpenColdBackend(
            cancellationToken: cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.Null(third.SessionId);
    }

    [Fact]
    public async Task IdleColdLimitIsAppliedPerProfile()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var firstProfile = CreateProfile(workspace, model: "model-one", name: "one");
        var secondProfile = CreateProfile(workspace, model: "model-two", name: "two");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(firstProfile, factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        var second = await runtime.CreateSessionAsync(cancellationToken);
        var third = await runtime.CreateSessionAsync(
            secondProfile, cancellationToken);
        var fourth = await runtime.CreateSessionAsync(
            secondProfile, cancellationToken);
        Assert.Equal(4, factory.Created);
        Assert.Equal(4, factory.Running);

        await first.DisposeAsync();
        Assert.Equal(4, factory.Running);
        await second.DisposeAsync();
        Assert.Equal(3, factory.Running);
        await third.DisposeAsync();
        Assert.Equal(3, factory.Running);
        await fourth.DisposeAsync();
        Assert.Equal(2, factory.Running);
    }

    [Fact]
    public async Task HotBackendIsOnlyUsedByItsBoundSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Runtime test");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        var firstSessionId = first.SessionId!;
        await first.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);
        await ReadUntilAsync(first.Events,
            ev => ev.Kind == GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);
        await first.DisposeAsync();

        await using var second = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.NotEqual(firstSessionId, second.SessionId);
        await second.DisposeAsync();

        await using var reopened = await runtime.OpenSessionAsync(
            firstSessionId, cancellationToken);
        Assert.Equal(2, factory.Created);
        var status = await reopened.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.Equal(firstSessionId, status.SessionId);
        Assert.True(status.IsHot);

        await using var third = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.NotEqual(firstSessionId, third.SessionId);
    }

    [Fact]
    public async Task HotBackendIsNotReusedWhileItsFrameIsStillRunning()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Runtime test");
        model.StreamDelay = TimeSpan.FromSeconds(2);
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        await first.SendAsync<object?>("UserAsk", ["hello"], cancellationToken);
        await first.DisposeAsync();

        await using var second = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.NotEqual(first.SessionId!, second.SessionId);
    }

    [Fact]
    public async Task HotQuotaEvictsLeastActiveIdleHotBackendWithoutEvictingRequestedBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace), factory,
            configureRuntime: options => options.MaxHotBackends = 2);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var firstId = await CreateHotSessionAsync(runtime, cancellationToken);
        await Task.Delay(30, cancellationToken);
        var secondId = await CreateHotSessionAsync(runtime, cancellationToken);
        await Task.Delay(30, cancellationToken);
        var thirdId = await CreateHotSessionAsync(runtime, cancellationToken);
        Assert.Equal(3, factory.Created);
        Assert.Equal(3, factory.Running);

        await using (var first = await runtime.OpenSessionAsync(
            firstId, cancellationToken))
        {
            Assert.Equal(3, factory.Created);
            Assert.Equal(2, factory.Running);
            var status = await first.SendAsync<BackendStatus>(
                "GetBackendStatus", cancellationToken);
            Assert.True(status.IsHot);
            Assert.Equal(firstId, status.SessionId);
        }

        await using (var reopenedSecond = await runtime.OpenSessionAsync(
            secondId, cancellationToken))
        {
            Assert.Equal(4, factory.Created);
            Assert.Equal(secondId, reopenedSecond.SessionId);
        }

        await using var reopenedThird = await runtime.OpenSessionAsync(
            thirdId, cancellationToken);
        Assert.Equal(4, factory.Created);
    }

    [Fact]
    public async Task DriverContentionWaitsForRelease()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        var waitingOpen = runtime.OpenSessionAsync(
            first.SessionId!, cancellationToken);
        Assert.Null(await runtime.TryOpenSessionAsync(
            first.SessionId!, cancellationToken: cancellationToken));
        Assert.False(await runtime.TryStopSessionAsync(
            first.SessionId!, cancellationToken: cancellationToken));
        await Task.Delay(50, cancellationToken);
        Assert.False(waitingOpen.IsCompleted);

        await first.DisposeAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => first.SendAsync<BackendStatus>(
                "GetBackendStatus", cancellationToken));

        var second = await waitingOpen;
        Assert.Equal(1, factory.Created);
        var status = await second.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.Equal(first.SessionId!, status.SessionId);

        var waitingStop = runtime.StopSessionAsync(
            first.SessionId!, cancellationToken);
        await Task.Delay(50, cancellationToken);
        Assert.False(waitingStop.IsCompleted);

        await second.DisposeAsync();
        await waitingStop;
        await using var third = await runtime.OpenSessionAsync(
            first.SessionId!, cancellationToken);
        Assert.Equal(2, factory.Created);
    }

    [Fact]
    public async Task TryApisWaitUpToTheRequestedTimeout()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Null(await runtime.TryOpenSessionAsync(
            first.SessionId!, TimeSpan.FromMilliseconds(60), cancellationToken));
        Assert.False(await runtime.TryStopSessionAsync(
            first.SessionId!, TimeSpan.FromMilliseconds(60), cancellationToken));

        var waitingOpen = runtime.TryOpenSessionAsync(
            first.SessionId!, TimeSpan.FromSeconds(5), cancellationToken);
        await Task.Delay(50, cancellationToken);
        Assert.False(waitingOpen.IsCompleted);
        await first.DisposeAsync();
        var second = await waitingOpen;
        Assert.NotNull(second);
        Assert.Equal(1, factory.Created);

        var waitingStop = runtime.TryStopSessionAsync(
            first.SessionId!, TimeSpan.FromSeconds(5), cancellationToken);
        await Task.Delay(50, cancellationToken);
        Assert.False(waitingStop.IsCompleted);
        await second!.DisposeAsync();
        Assert.True(await waitingStop);

        await using var third = await runtime.OpenSessionAsync(
            first.SessionId!, cancellationToken);
        Assert.Equal(2, factory.Created);
    }

    [Fact]
    public async Task FailedOpenSessionLeavesTheBackendReusable()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var profile = CreateProfile(workspace);
        var firstFactory = new CountingBackendFactory();
        await using var firstProvider = CreateProvider(profile, firstFactory);
        var firstRuntime = firstProvider.GetRequiredService<ISessionRuntime>();
        await using var locked = await firstRuntime.CreateSessionAsync(cancellationToken);

        var secondFactory = new CountingBackendFactory();
        await using var secondProvider = CreateProvider(profile, secondFactory);
        var secondRuntime = secondProvider.GetRequiredService<ISessionRuntime>();

        await Assert.ThrowsAsync<BackendCommandException>(
            () => secondRuntime.OpenSessionAsync(locked.SessionId!, cancellationToken));
        Assert.Equal(1, secondFactory.Created);

        await using var created = await secondRuntime.CreateSessionAsync(cancellationToken);
        Assert.Equal(1, secondFactory.Created);
        Assert.NotEqual(locked.SessionId, created.SessionId);
    }

    [Fact]
    public async Task DifferentConfigurationProfilesDoNotShareBackends()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var firstProfile = CreateProfile(workspace, model: "model-one", name: "one");
        var secondProfile = CreateProfile(workspace, model: "model-two", name: "two");
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(firstProfile, factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        await first.DisposeAsync();

        var second = await runtime.CreateSessionAsync(
            secondProfile, cancellationToken);
        Assert.Equal(2, factory.Created);
        await second.DisposeAsync();

        await using var third = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.NotEqual(first.SessionId!, second.SessionId);
        Assert.NotEqual(second.SessionId, third.SessionId);
    }

    [Fact]
    public async Task BackendExitEndsBindingAndNextOpenStartsANewBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var driver = await runtime.CreateSessionAsync(cancellationToken);
        var sessionId = driver.SessionId!;
        await driver.SendAsync<object?>("Exit", cancellationToken);
        await driver.Events.Completion.WaitAsync(
            TimeSpan.FromSeconds(10), cancellationToken);
        await driver.DisposeAsync();

        await using var reopened = await runtime.OpenSessionAsync(
            sessionId, cancellationToken);
        Assert.Equal(2, factory.Created);
        var status = await reopened.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.Equal(sessionId, status.SessionId);
        Assert.False(status.IsHot);
    }

    [Fact]
    public async Task StoppingSessionStopsItsBackend()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var driver = await runtime.CreateSessionAsync(cancellationToken);
        var sessionId = driver.SessionId!;
        await driver.DisposeAsync();
        await runtime.StopSessionAsync(sessionId, cancellationToken);

        await using var reopened = await runtime.OpenSessionAsync(
            sessionId, cancellationToken);
        Assert.Equal(2, factory.Created);
    }

    [Fact]
    public async Task SessionEventsAreFilteredAcrossColdReuse()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        var firstSessionId = first.SessionId!;
        await first.SendAsync<long>("AddUserText", ["first"], cancellationToken);
        await first.DisposeAsync();

        await using var second = await runtime.CreateSessionAsync(cancellationToken);
        Assert.Equal(1, factory.Created);
        await second.SendAsync<long>("AddUserText", ["second"], cancellationToken);
        var events = await ReadUntilAsync(second.Events,
            ev => ev.Kind == GlobalEvent.EventKind.MessageAppended &&
                ev.Message?.Kind == Message.MessageKind.User &&
                ev.Message.Content == "second",
            cancellationToken);

        Assert.All(events, ev => Assert.Equal(second.SessionId, ev.SessionId));
        Assert.DoesNotContain(events, ev => ev.SessionId == firstSessionId);
    }

    [Fact]
    public async Task InactiveBackendIsStoppedEvenWithAnIdleDriver()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace), factory,
            configureRuntime: options =>
            {
                options.BackendInactivityTimeout = TimeSpan.FromMilliseconds(300);
                options.BackendCleanupInterval = TimeSpan.FromMilliseconds(30);
            });
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);
        var sessionId = driver.SessionId!;

        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        SessionDriver? reopened = null;
        try
        {
            while (reopened is null)
            {
                try
                {
                    reopened = await runtime.OpenSessionAsync(
                        sessionId, timeout.Token);
                }
                catch (InvalidOperationException)
                {
                    await Task.Delay(20, timeout.Token);
                }
            }
        }
        catch (OperationCanceledException)
            when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                "The inactive backend was not stopped in time.");
        }

        Assert.Equal(2, factory.Created);
        Assert.Equal(sessionId, reopened.SessionId);
        await reopened.DisposeAsync();
        await driver.DisposeAsync();
    }

    [Fact]
    public async Task BackendActivityExtendsItsInactiveTimeout()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace), factory,
            configureRuntime: options =>
            {
                options.BackendInactivityTimeout = TimeSpan.FromMilliseconds(300);
                options.BackendCleanupInterval = TimeSpan.FromMilliseconds(20);
            });
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);

        for (var i = 0; i < 6; i++)
        {
            await Task.Delay(100, cancellationToken);
            await driver.SendAsync<BackendStatus>(
                "GetBackendStatus", cancellationToken);
        }

        Assert.Equal(1, factory.Created);
        await driver.DisposeAsync();
    }

    [Fact]
    public async Task ForceStopSessionKillsAnActiveBackendDuringAnAgentStep()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.StreamDelay = TimeSpan.FromSeconds(10);
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace, model.BaseUrl), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);
        var requestId = await driver.SendAsync<string>(
            "StepAgent", ["hello", "low", "4"], CancellationToken.None);
        Assert.False(string.IsNullOrWhiteSpace(requestId));
        var events = await ReadUntilAsync(driver.Events,
            ev => ev.Kind == GlobalEvent.EventKind.MessageChunkAppended,
            cancellationToken);
        Assert.DoesNotContain(events,
            ev => ev.Kind == GlobalEvent.EventKind.AgentStepFinished);

        await runtime.ForceStopSessionAsync(driver.SessionId!, cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => driver.SendAsync<BackendStatus>(
                "GetBackendStatus", cancellationToken));
        Assert.Equal(1, factory.Created);
        await driver.DisposeAsync();

        await using var reopened = await runtime.OpenSessionAsync(
            driver.SessionId!, cancellationToken);
        Assert.Equal(2, factory.Created);
        Assert.Equal(driver.SessionId, reopened.SessionId);
    }

    private static BackendProfile CreateProfile(TestWorkspace workspace,
        string? baseUrl = null, string model = "deepseek-flash", string name = "backend",
        string? apiKey = null)
    {
        return new BackendProfile
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = Path.Combine(workspace.Root, name + "-snapshot.json"),
            ApiKey = apiKey,
            Config = new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                DeepSeekEndpointBaseURL = baseUrl ?? "http://127.0.0.1:1",
                DeepSeekModel = model
            }
        };
    }

    private static async Task<string> CreateHotSessionAsync(ISessionRuntime runtime,
        CancellationToken cancellationToken)
    {
        await using var driver = await runtime.CreateSessionAsync(cancellationToken);
        await driver.SendAsync<object?>("StopFrame", [], cancellationToken);
        return driver.SessionId!;
    }

    private static ServiceProvider CreateProvider(BackendProfile profile,
        CountingBackendFactory factory,
        Action<SessionRuntimeOptions>? configureRuntime = null)
    {
        var services = new ServiceCollection();
        services.AddMochiClientSessions(options =>
        {
            options.DefaultProfile = profile;
            configureRuntime?.Invoke(options);
        });
        services.AddSingleton<IBackendFactory>(factory);
        return services.BuildServiceProvider();
    }

    private static async Task<List<GlobalEvent>> ReadUntilAsync(
        ChannelReader<GlobalEvent> reader, Func<GlobalEvent, bool> predicate,
        CancellationToken cancellationToken)
    {
        using var timeout =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var events = new List<GlobalEvent>();
        try
        {
            while (true)
            {
                var ev = await reader.ReadAsync(timeout.Token);
                events.Add(ev);
                if (predicate(ev))
                {
                    return events;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException("The expected backend event was not received in time.");
        }
    }

}
