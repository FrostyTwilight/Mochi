using Microsoft.Extensions.DependencyInjection;
using Mochi.Client;
using Mochi.Client.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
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
    public async Task ColdBackendIsReusedByAnotherSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        var firstSessionId = first.SessionId;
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
        var firstSessionId = first.SessionId;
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
        Assert.NotEqual(first.SessionId, second.SessionId);
    }

    [Fact]
    public async Task OnlyOneDriverCanOwnASession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(CreateProfile(workspace), factory);
        var runtime = provider.GetRequiredService<ISessionRuntime>();

        var first = await runtime.CreateSessionAsync(cancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.OpenSessionAsync(first.SessionId, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => runtime.StopSessionAsync(first.SessionId, cancellationToken));

        await first.DisposeAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => first.SendAsync<BackendStatus>(
                "GetBackendStatus", cancellationToken));

        await using var second = await runtime.OpenSessionAsync(
            first.SessionId, cancellationToken);
        Assert.Equal(1, factory.Created);
        var status = await second.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);
        Assert.Equal(first.SessionId, status.SessionId);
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
            () => secondRuntime.OpenSessionAsync(locked.SessionId, cancellationToken));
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
        Assert.NotEqual(first.SessionId, second.SessionId);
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
        var sessionId = driver.SessionId;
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
        var sessionId = driver.SessionId;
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
        var firstSessionId = first.SessionId;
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
    public async Task RecentDriverActivityPreventsCleanupAndUpdatesLastActivity()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace), factory, options =>
            {
                options.InactivityTimeout = TimeSpan.FromMinutes(10);
                options.CleanupInterval = TimeSpan.FromMinutes(10);
            });
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var manager = provider.GetRequiredService<SessionDriverManager>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);

        var initialActivity = driver.LastActivityAt;
        Assert.NotEqual(default, initialActivity);
        await Task.Delay(20, cancellationToken);
        await driver.SendAsync<BackendStatus>(
            "GetBackendStatus", cancellationToken);

        Assert.True(driver.LastActivityAt > initialActivity);
        Assert.Equal(0, await manager.CleanupInactiveAsync(cancellationToken));
        await driver.DisposeAsync();
    }

    [Fact]
    public async Task PeriodicCleanupReleasesInactiveDrivers()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var factory = new CountingBackendFactory();
        await using var provider = CreateProvider(
            CreateProfile(workspace), factory, options =>
            {
                options.InactivityTimeout = TimeSpan.FromMilliseconds(300);
                options.CleanupInterval = TimeSpan.FromMilliseconds(30);
            });
        var runtime = provider.GetRequiredService<ISessionRuntime>();
        var driver = await runtime.CreateSessionAsync(cancellationToken);
        var sessionId = driver.SessionId;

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
                "The inactive session driver was not released in time.");
        }

        Assert.Equal(sessionId, reopened.SessionId);
        Assert.Equal(1, factory.Created);
        await reopened.DisposeAsync();
        await driver.DisposeAsync();
    }

    private static BackendProfile CreateProfile(TestWorkspace workspace,
        string? baseUrl = null, string model = "deepseek-flash", string name = "backend")
    {
        return new BackendProfile
        {
            BackendExecutablePath = BackendProcess.ExecutablePath,
            WorkingDirectory = workspace.Root,
            SnapshotPath = Path.Combine(workspace.Root, name + "-snapshot.json"),
            Config = new BackendConfig
            {
                DataRoot = workspace.DataRoot,
                OpenAIEndpointBaseURL = baseUrl ?? "http://127.0.0.1:1",
                OpenAIModel = model
            }
        };
    }

    private static ServiceProvider CreateProvider(BackendProfile profile,
        CountingBackendFactory factory,
        Action<SessionDriverManagerOptions>? configureDriverManager = null)
    {
        var services = new ServiceCollection();
        services.AddMochiClientSessions(options =>
            options.DefaultProfile = profile);
        if (configureDriverManager is not null)
        {
            services.Configure(configureDriverManager);
        }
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
