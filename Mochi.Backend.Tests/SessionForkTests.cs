using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mochi.Backend.Data;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Sessions;

namespace Mochi.Backend.Tests;

public sealed class SessionForkTests
{
    [Fact]
    public async Task ForkSessionCopiesFullHistoryAcrossCompactWithoutSettingParent()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);

        var sourceId = GetSessionId(await backend.SendAsync("CreateSession"));
        var sourceMetadata = (await backend.SendAsync("GetMetadata"))
            .GetProperty("result").Deserialize<SessionMetadata>()!;
        sourceMetadata.SummaryName = "Source title";
        sourceMetadata.Workspace = @"C:\workspaces\fork";
        Assert.Equal(1, (await backend.SendAsync("SetMetadata",
            JsonSerializer.Serialize(sourceMetadata))).GetProperty("ok").GetInt32());

        await backend.SendAsync("AddSystemText", "before compact system");
        await backend.SendAsync("AddUserText", "before compact user");
        await backend.SendAsync("AddCompactText", "compact summary");
        await backend.SendAsync("AddUserText", "after compact user");
        await backend.SendAsync("UserAsk", "source question");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);

        var sourceMessages = await GetMessagesAsync(backend);
        Assert.Contains(sourceMessages, message =>
            message.GetProperty("Content").GetString() == "before compact user");
        Assert.Contains(sourceMessages, message =>
            message.GetProperty("Content").GetString() == "compact summary");
        Assert.True((await backend.SendAsync("GetBackendStatus"))
            .GetProperty("result").GetProperty("IsHot").GetBoolean());

        var forkResponse = await backend.SendAsync("ForkSession");
        Assert.Equal(1, forkResponse.GetProperty("ok").GetInt32());
        var childId = forkResponse.GetProperty("result").GetString()!;
        Assert.NotEqual(sourceId, childId);
        Assert.True(Guid.TryParseExact(childId, "N", out _));

        // Forking leaves the hot backend attached to the source session.
        Assert.Equal(sourceId, (await backend.SendAsync("GetSessionId"))
            .GetProperty("result").GetString());
        Assert.Equal(sourceId, (await backend.SendAsync("GetMetadata"))
            .GetProperty("result").GetProperty("SessionId").GetString());

        var childMetadata = (await backend.SendAsync("GetSessionMetadata", childId))
            .GetProperty("result").Deserialize<SessionMetadata>()!;
        Assert.Equal("", childMetadata.Parent);
        Assert.Equal("Source title", childMetadata.SummaryName);
        Assert.Equal(@"C:\workspaces\fork", childMetadata.Workspace);
        Assert.False(childMetadata.IsInvalid);
        Assert.True(childMetadata.CreatedAt > 0);

        await using var childBackend = BackendProcess.Start(workspace, model.BaseUrl);
        Assert.Equal(1, (await childBackend.SendAsync("OpenSession", childId))
            .GetProperty("ok").GetInt32());
        Assert.Equal(
            sourceMessages.Select(message => message.GetRawText()),
            (await GetMessagesAsync(childBackend)).Select(message => message.GetRawText()));

        var sessions = (await backend.SendAsync("QuerySessions"))
            .GetProperty("result").EnumerateArray().ToArray();
        Assert.Contains(sessions, session =>
            session.GetProperty("SessionId").GetString() == childId &&
            session.GetProperty("Parent").GetString() == "");

        Assert.Equal(1, (await childBackend.SendAsync("UserAsk", "child question"))
            .GetProperty("ok").GetInt32());
        await WaitForEventAsync(childBackend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);

        var requestBody = Assert.Single(model.RequestBodies, body =>
            body.Contains("child question"));
        Assert.Contains("compact summary", requestBody);
        Assert.Contains("after compact user", requestBody);
        Assert.Contains("source question", requestBody);
        Assert.DoesNotContain("before compact system", requestBody);
        Assert.DoesNotContain("before compact user", requestBody);
        Assert.Equal(sourceMessages.Length, (await GetMessagesAsync(backend)).Length);
    }

    [Fact]
    public async Task ForkSessionCopiesMessagesThroughTheSpecifiedBoundary()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);

        GetSessionId(await backend.SendAsync("CreateSession"));
        await backend.SendAsync("AddSystemText", "before compact");
        await backend.SendAsync("AddCompactText", "compact");
        var boundaryId = (await backend.SendAsync("AddUserText", "boundary user"))
            .GetProperty("result").GetInt64();
        await backend.SendAsync("AddUserText", "after boundary");

        var invalid = await backend.SendAsync("ForkSession", "999999");
        Assert.Equal(0, invalid.GetProperty("ok").GetInt32());
        Assert.Equal("System.InvalidOperationException",
            invalid.GetProperty("error").GetProperty("Type").GetString());
        Assert.Single((await backend.SendAsync("QuerySessions"))
            .GetProperty("result").EnumerateArray());

        var sourceMessages = await GetMessagesAsync(backend);
        var expectedMessages = sourceMessages
            .Where(message => message.GetProperty("Id").GetInt64() <= boundaryId)
            .Select(message => message.GetRawText())
            .ToArray();

        model.FailNextRequestWithInputLimit();
        await backend.SendAsync("UserAsk", "too large");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFailed,
            cancellationToken);
        Assert.True((await backend.SendAsync("GetMetadata"))
            .GetProperty("result").GetProperty("IsInvalid").GetBoolean());

        var forkResponse = await backend.SendAsync(
            "ForkSession", boundaryId.ToString());
        Assert.Equal(1, forkResponse.GetProperty("ok").GetInt32());
        var childId = forkResponse.GetProperty("result").GetString()!;
        var childMetadata = (await backend.SendAsync("GetSessionMetadata", childId))
            .GetProperty("result").Deserialize<SessionMetadata>()!;
        Assert.Equal("", childMetadata.Parent);
        Assert.False(childMetadata.IsInvalid);

        await using var childBackend = BackendProcess.Start(workspace, model.BaseUrl);
        Assert.Equal(1, (await childBackend.SendAsync("OpenSession", childId))
            .GetProperty("ok").GetInt32());
        var childMessages = await GetMessagesAsync(childBackend);
        Assert.Equal(expectedMessages,
            childMessages.Select(message => message.GetRawText()));
        Assert.Equal(boundaryId, childMessages[^1].GetProperty("Id").GetInt64());
        Assert.Contains(childMessages, message =>
            message.GetProperty("Content").GetString() == "before compact");
        Assert.Contains(childMessages, message =>
            message.GetProperty("Content").GetString() == "compact");
        Assert.DoesNotContain(childMessages, message =>
            message.GetProperty("Content").GetString() == "after boundary");
    }

    [Fact]
    public async Task ParentMetadataCanBeSetAndIsNotInheritedByFork()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        var provider = CreateProvider(workspace);
        var manager = provider.GetRequiredService<SessionManagerService>();
        var sourceId = await manager.CreateSessionAsync(cancellationToken);
        var childId = await manager.CreateSessionAsync(cancellationToken);
        var changed = JsonSerializer.Deserialize<SessionMetadata>(
            JsonSerializer.Serialize(await manager.GetMetadataAsync(cancellationToken)))!;
        changed.Parent = sourceId;
        changed.SummaryName = "Child title";
        changed.Workspace = @"C:\workspaces\child";
        var updated = await manager.SetMetadataAsync(changed, cancellationToken);
        Assert.Equal(sourceId, updated.Parent);

        var forkId = await manager.ForkSessionAsync(cancellationToken: cancellationToken);
        var fork = await manager.GetSessionMetadataAsync(forkId, cancellationToken);
        Assert.Equal("", fork.Parent);
        Assert.Equal("Child title", fork.SummaryName);
        Assert.Equal(@"C:\workspaces\child", fork.Workspace);
        await provider.DisposeAsync();

        await using var idleProvider = CreateProvider(workspace);
        var idleManager = idleProvider.GetRequiredService<SessionManagerService>();
        var sessions = await idleManager.QuerySessionsAsync(
            cancellationToken: cancellationToken);
        Assert.Equal(sourceId, Assert.Single(sessions,
            session => session.SessionId == childId).Parent);
        Assert.Equal("", Assert.Single(sessions,
            session => session.SessionId == forkId).Parent);

        await File.WriteAllTextAsync(
            Path.Combine(workspace.DataRoot, "sessions.db.schema"), "4", cancellationToken);
        var rebuilt = await idleManager.QuerySessionsAsync(
            cancellationToken: cancellationToken);
        Assert.Equal(sourceId, Assert.Single(rebuilt,
            session => session.SessionId == childId).Parent);
        Assert.Equal("", Assert.Single(rebuilt,
            session => session.SessionId == forkId).Parent);
    }

    private static ServiceProvider CreateProvider(TestWorkspace workspace)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<BackendConfig>(config => config.DataRoot = workspace.DataRoot);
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

    private static string GetSessionId(JsonElement response)
    {
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetString()!;
    }

    private static async Task<JsonElement[]> GetMessagesAsync(BackendProcess backend)
    {
        var response = await backend.SendAsync("GetMessages", "0", "100");
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").EnumerateArray()
            .Select(message => message.Clone())
            .ToArray();
    }

    private static async Task WaitForEventAsync(BackendProcess backend,
        GlobalEvent.EventKind kind, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var response = await backend.SendAsync("QueryGlobalEvents", "100");
            Assert.Equal(1, response.GetProperty("ok").GetInt32());
            if (response.GetProperty("result").EnumerateArray().Any(ev =>
                    ev.GetProperty("Kind").GetInt32() == (int)kind))
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException("The expected event did not arrive in time.");
            }
            await Task.Delay(25, cancellationToken);
        }
    }
}
