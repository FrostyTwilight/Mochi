using Mochi.Protocol.Sessions;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class SessionCatalogIntegrationTests
{
    [Fact]
    public async Task FirstChatCompletionTitleBecomesSummaryAndIsNotReplaced()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Garden planning");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);

        var sessionId = GetSessionId(await backend.SendAsync("CreateSession"));
        Assert.Equal(1,
            (await backend.SendAsync("UserAsk", "Help me plan a vegetable garden"))
                .GetProperty("ok").GetInt32());

        await WaitForFrameFinishedAsync(backend, cancellationToken);

        var matches = await backend.SendAsync("QuerySessions", "GARDEN");
        var session = Assert.Single(GetSessions(matches));
        Assert.Equal(sessionId, session.GetProperty("SessionId").GetString());
        Assert.Equal("Garden planning", session.GetProperty("SummaryName").GetString());

        var metadataPath = Path.Combine(workspace.DataRoot, "sessions",
            sessionId, "metadata.json");
        var metadata = JsonSerializer.Deserialize<SessionMetadata>(
            await File.ReadAllTextAsync(metadataPath, cancellationToken))!;
        Assert.Equal("Garden planning", metadata.SummaryName);

        Assert.Equal(1, model.RequestCount);
        Assert.Equal([true], model.TitleRequested);
        Assert.Contains("Help me plan a vegetable garden", model.RequestBodies[0]);

        Assert.Equal(1,
            (await backend.SendAsync("UserAsk", "I also want to grow tomatoes"))
                .GetProperty("ok").GetInt32());
        await WaitForAsync(() => model.RequestCount >= 2, cancellationToken);
        await WaitForFrameFinishedAsync(backend, cancellationToken);

        Assert.Equal([true, false], model.TitleRequested);
        var unchanged = Assert.Single(GetSessions(
            await backend.SendAsync("QuerySessions", "GARDEN")));
        Assert.Equal("Garden planning", unchanged.GetProperty("SummaryName").GetString());
        var persisted = JsonSerializer.Deserialize<SessionMetadata>(
            await File.ReadAllTextAsync(metadataPath, cancellationToken))!;
        Assert.Equal("Garden planning", persisted.SummaryName);
    }

    [Fact]
    public async Task MissingTitleStaysEmptyAndIsRequestedAgain()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);

        var sessionId = GetSessionId(await backend.SendAsync("CreateSession"));
        Assert.Equal(1,
            (await backend.SendAsync("UserAsk", "Help me plan a garden"))
                .GetProperty("ok").GetInt32());
        await WaitForFrameFinishedAsync(backend, cancellationToken);

        Assert.Equal([true], model.TitleRequested);
        Assert.Equal("", Assert.Single(GetSessions(
            await backend.SendAsync("QuerySessions"))).GetProperty("SummaryName").GetString());

        await backend.SendAsync("UserAsk", "I also want to grow tomatoes");
        await WaitForAsync(() => model.RequestCount >= 2, cancellationToken);
        await WaitForFrameFinishedAsync(backend, cancellationToken);

        Assert.Equal([true, true], model.TitleRequested);
        var sessions = GetSessions(await backend.SendAsync("QuerySessions"));
        var session = Assert.Single(sessions);
        Assert.Equal(sessionId, session.GetProperty("SessionId").GetString());
        Assert.Equal("", session.GetProperty("SummaryName").GetString());
    }

    [Fact]
    public async Task ChatFrameFailurePublishesErrorEventAndNextFrameCanStart()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Garden planning");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        var sessionId = GetSessionId(await backend.SendAsync("CreateSession"));

        model.FailNextRequest();
        Assert.Equal(1, (await backend.SendAsync("UserAsk", "fail"))
            .GetProperty("ok").GetInt32());

        var failedEvents = await WaitForGlobalEventAsync(backend,
            GlobalEvent.EventKind.ChatFrameFailed, cancellationToken);
        Assert.All(failedEvents, ev =>
            Assert.Equal(sessionId, ev.GetProperty("SessionId").GetString()));
        Assert.DoesNotContain(failedEvents, ev =>
            ev.GetProperty("Kind").GetInt32() ==
                (int)GlobalEvent.EventKind.ChatFrameFinished);
        var failed = Assert.Single(failedEvents, ev =>
            ev.GetProperty("Kind").GetInt32() ==
                (int)GlobalEvent.EventKind.ChatFrameFailed);
        var error = failed.GetProperty("Error");
        Assert.NotEmpty(error.GetProperty("Type").GetString()!);
        Assert.NotEmpty(error.GetProperty("Message").GetString()!);
        var failedAssistant = Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Assistant);
        Assert.Equal(MessageFinishReasons.Failed,
            failedAssistant.GetProperty("FinishReason").GetString());
        Assert.True(failedAssistant.GetProperty("IsBroken").GetBoolean());
        Assert.False((await backend.SendAsync("GetMetadata"))
            .GetProperty("result").GetProperty("IsInvalid").GetBoolean());

        Assert.Equal(1, (await backend.SendAsync("UserAsk", "retry"))
            .GetProperty("ok").GetInt32());
        await WaitForFrameFinishedAsync(backend, cancellationToken);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task AssistantMessageStoresProviderFinishReason()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");

        await backend.SendAsync("UserAsk", "hello");
        var events = await WaitForGlobalEventAsync(backend,
            GlobalEvent.EventKind.ChatFrameFinished, cancellationToken);

        var assistant = Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Assistant);
        Assert.Equal("stop", assistant.GetProperty("FinishReason").GetString());
        Assert.False(assistant.GetProperty("IsBroken").GetBoolean());
        var flushed = Assert.Single(events, ev =>
            ev.GetProperty("Kind").GetInt32() ==
                (int)GlobalEvent.EventKind.MessageChunkFlushed);
        Assert.Equal("stop",
            flushed.GetProperty("Message").GetProperty("FinishReason").GetString());
    }

    [Fact]
    public async Task ChatHistoryRestoresProviderToolcallIds()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.ReturnToolCallOnce("call_provider");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");

        await backend.SendAsync("UserAsk", "What is the weather?");
        await WaitForFrameFinishedAsync(backend, cancellationToken);
        var toolcall = Assert.Single(await GetMessagesAsync(backend), message =>
            message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Toolcall);
        var storedToolcallId = toolcall.GetProperty("ToolCallId").GetString()!;
        var storedAssistant = Assert.Single(await GetMessagesAsync(backend), message =>
            message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Assistant);
        Assert.Equal("tool_calls",
            storedAssistant.GetProperty("FinishReason").GetString());
        Assert.False(toolcall.GetProperty("IsBroken").GetBoolean());
        Assert.False(storedAssistant.GetProperty("IsBroken").GetBoolean());
        Assert.Equal("call_provider",
            ToolcallIds.GetProviderId(storedToolcallId));

        Assert.Equal(1, (await backend.SendAsync("RunToolcall", storedToolcallId))
            .GetProperty("ok").GetInt32());
        await backend.SendAsync("UserAsk", "Thanks");
        await WaitForFrameFinishedAsync(backend, cancellationToken);

        Assert.Equal(2, model.RequestCount);
        var body = model.RequestBodies[1];
        Assert.Contains("\"id\":\"call_provider\"", body);
        Assert.Contains("\"tool_call_id\":\"call_provider\"", body);
        Assert.DoesNotContain(storedToolcallId, body);
    }

    [Fact]
    public async Task UnpairedToolcallFailsRunFrameUntilResultIsAppended()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.ReturnToolCallOnce("call_provider");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");

        await backend.SendAsync("UserAsk", "What is the weather?");
        await WaitForFrameFinishedAsync(backend, cancellationToken);
        var storedToolcallId = Assert.Single(await GetMessagesAsync(backend), message =>
                message.GetProperty("Kind").GetInt32() ==
                    (int)Message.MessageKind.Toolcall)
            .GetProperty("ToolCallId").GetString()!;
        Assert.Equal(1, model.RequestCount);

        var failed = await backend.SendAsync("RunFrame");
        Assert.Equal(0, failed.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            failed.GetProperty("error").GetProperty("Type").GetString());
        Assert.Contains("Toolcall", failed.GetProperty("error").GetProperty("Message")
            .GetString());
        Assert.Equal(1, model.RequestCount);

        Assert.Equal(1, (await backend.SendAsync("RunToolcall", storedToolcallId))
            .GetProperty("ok").GetInt32());
        Assert.Equal(1, (await backend.SendAsync("RunFrame"))
            .GetProperty("ok").GetInt32());
        await WaitForFrameFinishedAsync(backend, cancellationToken);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task StoppedChatFrameStoresCancelledFinishReason()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.StreamDelay = TimeSpan.FromSeconds(5);
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");

        await backend.SendAsync("UserAsk", "hello");
        await WaitForAsync(async () =>
        {
            var count = await backend.SendAsync("GetMessagesCount");
            return count.GetProperty("result").GetInt32() >= 2;
        }, cancellationToken);
        var streamingAssistant = Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Assistant);
        Assert.True(streamingAssistant.GetProperty("IsBroken").GetBoolean());
        await backend.SendAsync("StopFrame");
        await WaitForFrameFinishedAsync(backend, cancellationToken);

        var assistant = Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Assistant);
        Assert.Equal(MessageFinishReasons.Cancelled,
            assistant.GetProperty("FinishReason").GetString());
        Assert.False(assistant.GetProperty("IsBroken").GetBoolean());
    }

    [Fact]
    public async Task StreamWithoutFinishReasonStoresIncomplete()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        model.FinalFinishReason = null;
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");

        await backend.SendAsync("UserAsk", "hello");
        await WaitForFrameFinishedAsync(backend, cancellationToken);

        var assistant = Assert.Single(await GetMessagesAsync(backend),
            message => message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Assistant);
        Assert.Equal(MessageFinishReasons.Incomplete,
            assistant.GetProperty("FinishReason").GetString());
    }

    [Fact]
    public async Task QuerySessionsListsAndSearchesSessionsAcrossBackendProcesses()
    {
        using var workspace = new TestWorkspace();
        await using var first = BackendProcess.Start(workspace);
        await using var second = BackendProcess.Start(workspace);

        var firstSession = GetSessionId(await first.SendAsync("CreateSession"));
        var secondSession = GetSessionId(await second.SendAsync("CreateSession"));
        var metadataPath = Path.Combine(workspace.DataRoot, "sessions", firstSession,
            "metadata.json");
        Assert.True(File.Exists(metadataPath));

        var all = await first.SendAsync("QuerySessions");
        Assert.Equal(
            new[] { firstSession, secondSession }.Order(),
            GetSessionIds(all).Order());
        Assert.All(GetSessions(all), session =>
            Assert.Equal("", session.GetProperty("SummaryName").GetString()));

        var metadata = JsonSerializer.Deserialize<SessionMetadata>(
            (await first.SendAsync("GetMetadata")).GetProperty("result").GetRawText())!;
        metadata.SummaryName = "Garden notes";
        var updated = await first.SendAsync(
            "SetMetadata", JsonSerializer.Serialize(metadata));
        Assert.Equal(1, updated.GetProperty("ok").GetInt32());
        await first.StopAsync();

        await using var third = BackendProcess.Start(workspace);
        var matches = await third.SendAsync("QuerySessions", "GARDEN");
        var match = Assert.Single(GetSessions(matches));
        Assert.Equal(firstSession, match.GetProperty("SessionId").GetString());
        Assert.Equal("Garden notes", match.GetProperty("SummaryName").GetString());

        var noMatches = await third.SendAsync("QuerySessions", "does-not-exist");
        Assert.Empty(GetSessions(noMatches));
    }

    [Fact]
    public async Task TemporaryChatDoesNotAddSessionMessagesOrTitle()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("Garden planning");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        GetSessionId(await backend.SendAsync("CreateSession"));

        var response = await backend.SendAsync("TemporaryChat", "Hello temporary chat");
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        Assert.Equal("Here is a reply.", response.GetProperty("result").GetString());

        var count = await backend.SendAsync("GetMessagesCount");
        Assert.Equal(0, count.GetProperty("result").GetInt32());
        var session = Assert.Single(GetSessions(await backend.SendAsync("QuerySessions")));
        Assert.Equal("", session.GetProperty("SummaryName").GetString());
        Assert.Equal(1, model.RequestCount);
        Assert.Contains("Hello temporary chat", model.RequestBodies[0]);
    }

    [Fact]
    public async Task ConcurrentFirstQueriesShareAFreshCatalog()
    {
        using var workspace = new TestWorkspace();
        const int backendCount = 6;
        var backends = Enumerable.Range(0, backendCount)
            .Select(_ => BackendProcess.Start(workspace))
            .ToArray();
        try
        {
            var responses = await Task.WhenAll(
                backends.Select(backend => backend.SendAsync("QuerySessions")));
            Assert.All(responses,
                response => Assert.Equal(1, response.GetProperty("ok").GetInt32()));
        }
        finally
        {
            foreach (var backend in backends)
            {
                await backend.StopAsync();
            }
        }
    }

    [Fact]
    public async Task ConcurrentSessionCreatesAcrossBackendsAllSucceed()
    {
        using var workspace = new TestWorkspace();
        const int backendCount = 6;
        const int sessionsPerBackend = 20;
        var backends = Enumerable.Range(0, backendCount)
            .Select(_ => BackendProcess.Start(workspace))
            .ToArray();
        try
        {
            await Task.WhenAll(backends.Select(async backend =>
            {
                for (var i = 0; i < sessionsPerBackend; i++)
                {
                    Assert.Equal(1,
                        (await backend.SendAsync("CreateSession")).GetProperty("ok").GetInt32());
                }
            }));

            var sessions = GetSessions(await backends[0].SendAsync("QuerySessions"));
            Assert.Equal(backendCount * sessionsPerBackend, sessions.Length);
        }
        finally
        {
            foreach (var backend in backends)
            {
                await backend.StopAsync();
            }
        }
    }

    [Fact]
    public async Task MetadataCommandsReadAndWriteWorkspaceWithoutOpeningAnotherSession()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var ownerBackend = BackendProcess.Start(workspace);
        var ownerSession = GetSessionId(await ownerBackend.SendAsync("CreateSession"));
        const string workspacePath = @"C:\workspaces\garden project";

        var initial = await ownerBackend.SendAsync("GetMetadata");
        var metadata = JsonSerializer.Deserialize<SessionMetadata>(
            initial.GetProperty("result").GetRawText())!;
        metadata.SummaryName = "Garden planning";
        metadata.Workspace = workspacePath;
        var setResponse = await ownerBackend.SendAsync(
            "SetMetadata", JsonSerializer.Serialize(metadata));
        Assert.Equal(1, setResponse.GetProperty("ok").GetInt32());
        var updated = setResponse.GetProperty("result");
        Assert.Equal(ownerSession, updated.GetProperty("SessionId").GetString());
        Assert.Equal("Garden planning", updated.GetProperty("SummaryName").GetString());
        Assert.Equal(workspacePath, updated.GetProperty("Workspace").GetString());

        var current = await ownerBackend.SendAsync("GetMetadata");
        Assert.Equal(1, current.GetProperty("ok").GetInt32());
        Assert.Equal("Garden planning",
            current.GetProperty("result").GetProperty("SummaryName").GetString());
        Assert.Equal(workspacePath,
            current.GetProperty("result").GetProperty("Workspace").GetString());

        var queried = Assert.Single(GetSessions(await ownerBackend.SendAsync("QuerySessions")));
        Assert.Equal("Garden planning", queried.GetProperty("SummaryName").GetString());
        Assert.Equal(workspacePath, queried.GetProperty("Workspace").GetString());
        var persisted = JsonSerializer.Deserialize<SessionMetadata>(
            await File.ReadAllTextAsync(Path.Combine(workspace.DataRoot, "sessions",
                ownerSession, "metadata.json"), cancellationToken))!;
        Assert.Equal("Garden planning", persisted.SummaryName);
        Assert.Equal(workspacePath, persisted.Workspace);

        await using var readerBackend = BackendProcess.Start(workspace);
        var readResponse = await readerBackend.SendAsync(
            "GetSessionMetadata", ownerSession);
        Assert.Equal(1, readResponse.GetProperty("ok").GetInt32());
        Assert.Equal("Garden planning",
            readResponse.GetProperty("result").GetProperty("SummaryName").GetString());
        Assert.Equal(workspacePath,
            readResponse.GetProperty("result").GetProperty("Workspace").GetString());
        Assert.Equal("",
            (await readerBackend.SendAsync("GetSessionId")).GetProperty("result").GetString());

        var readerSession = GetSessionId(await readerBackend.SendAsync("CreateSession"));
        await readerBackend.SendAsync("GetSessionMetadata", ownerSession);
        Assert.Equal(readerSession,
            (await readerBackend.SendAsync("GetSessionId")).GetProperty("result").GetString());
    }

    private static JsonElement[] GetSessions(JsonElement response)
    {
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").EnumerateArray()
            .Select(x => x.Clone())
            .ToArray();
    }

    private static string[] GetSessionIds(JsonElement response)
    {
        return GetSessions(response)
            .Select(x => x.GetProperty("SessionId").GetString()!)
            .ToArray();
    }

    private static string GetSessionId(JsonElement response)
    {
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetString()
            ?? throw new InvalidOperationException("The backend returned no session id.");
    }

    private static async Task<JsonElement[]> GetMessagesAsync(BackendProcess backend)
    {
        var response = await backend.SendAsync("GetMessages", "0", "100");
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").EnumerateArray()
            .Select(x => x.Clone())
            .ToArray();
    }

    private static async Task WaitForFrameFinishedAsync(BackendProcess backend,
        CancellationToken cancellationToken)
    {
        await WaitForGlobalEventAsync(backend,
            GlobalEvent.EventKind.ChatFrameFinished, cancellationToken);
    }

    private static async Task<List<JsonElement>> WaitForGlobalEventAsync(
        BackendProcess backend, GlobalEvent.EventKind kind,
        CancellationToken cancellationToken)
    {
        var collected = new List<JsonElement>();
        await WaitForAsync(async () =>
        {
            var events = await backend.SendAsync("QueryGlobalEvents", "100");
            Assert.Equal(1, events.GetProperty("ok").GetInt32());
            collected.AddRange(events.GetProperty("result").EnumerateArray()
                .Select(x => x.Clone()));
            return collected.Any(x => x.GetProperty("Kind").GetInt32() == (int)kind);
        }, cancellationToken);
        return collected;
    }

    private static async Task WaitForAsync(Func<bool> condition,
        CancellationToken cancellationToken)
    {
        await WaitForAsync(() => Task.FromResult(condition()), cancellationToken);
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!await condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("The expected backend state was not reached in time.");
            }
            await Task.Delay(25, cancellationToken);
        }
    }
}
