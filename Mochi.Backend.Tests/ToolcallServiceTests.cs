using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Commands.Sessions;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Backend.Services.Tools;
using Mochi.Backend.Services.Tools.Builtins.Web;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.ClientModel;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class ToolcallServiceTests : IDisposable
{
    private readonly TestWorkspace _workspace = new();

    private ServiceProvider CreateProvider(params ITool[] tools)
    {
        var services = new ServiceCollection();
        services.Configure<BackendConfig>(config => config.DataRoot = _workspace.DataRoot);
        var output = new TestEventOutput();
        services.AddSingleton(output);
        services.AddSingleton(output.Output);
        services.AddSingleton<GlobalEventService>();
        services.AddSingleton<SessionCatalogService>();
        services.AddScoped<SessionFileService>();
        services.AddScoped<SessionMetadataService>();
        services.AddScoped<SessionMessageManagerService>();
        services.AddScoped<ChatHistoryService>();
        services.AddSingleton<ToolCatalog>();
        services.AddTools();
        services.AddSingleton(new ApiKeyCredential("sk-test"));
        services.AddSingleton<WebToolClient>();
        services.AddSingleton<ToolActivation>();
        services.AddSingleton<IFileSystem, PhysicalFileSystem>();
        services.AddScoped<ToolRegistry>();
        services.AddScoped<ToolExecutor>();
        services.AddScoped<ToolcallService>();
        foreach (var tool in tools)
        {
            services.AddSingleton(tool);
        }
        return services.BuildServiceProvider();
    }

    [Fact]
    public async Task RunAndDenyAppendToolcallResultsAndRejectDuplicates()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var events = provider.GetRequiredService<TestEventOutput>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["echo"], true);

        var runMessage = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-run",
            ToolCallFuncName = "echo",
            ToolCallFuncArgs = """{"text":"run result"}"""
        };
        await messages.AppendMessageAsync(runMessage);
        var ownedIdParts = runMessage.ToolCallId!.Split(ToolcallIds.Separator, 2);
        Assert.True(Guid.TryParseExact(ownedIdParts[0], "N", out _));
        Assert.Equal("call-run", ownedIdParts[1]);
        Assert.Equal("call-run", ToolcallIds.GetProviderId(runMessage.ToolCallId));
        Assert.Equal("legacy-call", ToolcallIds.GetProviderId("legacy-call"));
        Assert.True(events.TryDequeue(out var toolcallEvent));
        Assert.Equal(GlobalEvent.EventKind.MessageAppended, toolcallEvent.Kind);
        Assert.Equal(file.SessionId, toolcallEvent.SessionId);
        var toolcallId = toolcallEvent.Message!.ToolCallId!;
        Assert.Equal(runMessage.ToolCallId, toolcallId);

        var result = Assert.Single(await tools.RunAsync(
            [toolcallId], cancellationToken));
        Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
        Assert.Equal(toolcallId, result.ToolCallId);
        Assert.Equal("run result", result.Content);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync([toolcallId], cancellationToken));

        events.Clear();
        var denyMessage = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-deny",
            ToolCallFuncName = "delete_file",
            ToolCallFuncArgs = "{}"
        };
        await messages.AppendMessageAsync(denyMessage);
        Assert.True(events.TryDequeue(out var denyEvent));
        var denyId = denyEvent.Message!.ToolCallId!;
        var denied = Assert.Single((Message[])(await new DenyToolcallCommand(tools).Execute(
            new DenyToolcallArgs([denyId]), TextWriter.Null, cancellationToken))!);
        Assert.Equal(Message.MessageKind.ToolcallResult, denied.Kind);
        Assert.Equal(denyId, denied.ToolCallId);
        Assert.Equal(ToolcallService.DeniedResult, denied.Content);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.DenyAsync([denyId], cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync(["missing"], cancellationToken));

        Assert.Equal(4, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task ReusedProviderToolcallIdsGetDistinctStoredIds()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var events = provider.GetRequiredService<TestEventOutput>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["echo"], true);

        var firstMessage = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-reused",
            ToolCallFuncName = "echo",
            ToolCallFuncArgs = """{"text":"first"}"""
        };
        await messages.AppendMessageAsync(firstMessage);
        var first = Assert.Single(await tools.RunAsync(
            [firstMessage.ToolCallId!], cancellationToken));

        events.Clear();
        var secondMessage = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "call-reused",
            ToolCallFuncName = "echo",
            ToolCallFuncArgs = """{"text":"second"}"""
        };
        await messages.AppendMessageAsync(secondMessage);
        Assert.True(events.TryDequeue(out var secondEvent));
        Assert.NotEqual(firstMessage.ToolCallId, secondMessage.ToolCallId);
        var secondResult = Assert.Single(await tools.RunAsync(
            [secondMessage.ToolCallId!], cancellationToken));

        Assert.True(secondResult.Id > secondEvent.Message!.Id);
        Assert.True(first.Id < secondEvent.Message.Id);
        Assert.NotEqual(first.Id, secondResult.Id);
    }

    [Fact]
    public async Task BatchRunAndDenyProcessMultipleToolcallsInArgumentOrder()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["echo"], true);
        string[] rawToolCallIds =
            ["run-1", "run-2", "run-3", "deny-1", "deny-2", "deny-3"];
        var toolCallIds = new Dictionary<string, string>();
        foreach (var rawToolCallId in rawToolCallIds)
        {
            toolCallIds.Add(rawToolCallId,
                await AppendToolcallAsync(messages, rawToolCallId));
        }

        var runResults = await tools.RunAsync(
            [toolCallIds["run-1"], toolCallIds["run-2"]], cancellationToken);
        Assert.Equal(
            [toolCallIds["run-1"], toolCallIds["run-2"]],
            runResults.Select(x => x.ToolCallId));
        Assert.All(runResults, result =>
        {
            Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
            Assert.Equal("ok", result.Content);
        });

        var denyResults = (Message[])(await new DenyToolcallCommand(tools).Execute(
            new DenyToolcallArgs([toolCallIds["deny-1"], toolCallIds["deny-2"]]),
            TextWriter.Null, cancellationToken))!;
        Assert.Equal(
            [toolCallIds["deny-1"], toolCallIds["deny-2"]],
            denyResults.Select(x => x.ToolCallId));
        Assert.All(denyResults, result =>
        {
            Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
            Assert.Equal(ToolcallService.DeniedResult, result.Content);
        });

        var messageCount = await messages.GetMessagesCountAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync(
                [toolCallIds["run-3"], "missing"], cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.DenyAsync(
                [toolCallIds["deny-3"], toolCallIds["deny-3"]], cancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(
            () => tools.RunAsync([], cancellationToken));
        Assert.Equal(messageCount, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task CancelPendingAppendsCancelledResultsForActiveUnresolvedToolcalls()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var tools = provider.GetRequiredService<ToolcallService>();
        var history = provider.GetRequiredService<ChatHistoryService>();

        var staleId = await AppendToolcallAsync(messages, "stale");
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Compact,
            Content = "summary"
        });
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Assistant,
            Content = "calling tools"
        });
        var firstId = await AppendToolcallAsync(messages, "pending-1");
        var resolvedId = await AppendToolcallAsync(messages, "resolved");
        var broken = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "broken",
            ToolCallFuncName = "echo",
            ToolCallFuncArgs = """{"text":"ignored"}""",
            IsBroken = true
        };
        await messages.AppendMessageAsync(broken);
        var secondId = await AppendToolcallAsync(messages, "pending-2");
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = resolvedId,
            Content = "done"
        });
        Assert.Null(await history.SyncAsync());

        var results = (Message[])(await new CancelToolcallsCommand(tools).Execute(
            TextWriter.Null, cancellationToken))!;

        Assert.Equal(
            [firstId, secondId], results.Select(result => result.ToolCallId));
        Assert.All(results, result =>
        {
            Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
            Assert.Equal(ToolcallService.CancelledResult, result.Content);
        });
        Assert.NotNull(await history.SyncAsync());
        var allMessages = await messages.GetMessagesAfterAsync(0);
        Assert.DoesNotContain(allMessages, message =>
            message.Kind == Message.MessageKind.ToolcallResult &&
            (message.ToolCallId == staleId ||
             message.ToolCallId == broken.ToolCallId));
        var messageCount = await messages.GetMessagesCountAsync();
        Assert.Empty(await tools.CancelPendingAsync(cancellationToken));
        Assert.Equal(messageCount, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task RunAndDenyRejectBrokenToolcalls()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var tools = provider.GetRequiredService<ToolcallService>();
        var broken = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = "broken",
            ToolCallFuncName = "echo",
            ToolCallFuncArgs = """{"text":"ignored"}""",
            IsBroken = true
        };
        await messages.AppendMessageAsync(broken);
        var messageCount = await messages.GetMessagesCountAsync();

        var runError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync([broken.ToolCallId!], cancellationToken));
        var denyError = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.DenyAsync([broken.ToolCallId!], cancellationToken));

        Assert.Contains("broken", runError.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("broken", denyError.Message,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(messageCount, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task RunAndDenyOnlyAcceptActiveHistoryPendingToolcalls()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["echo"], true);

        var staleId = await AppendToolcallAsync(messages, "stale");
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Compact,
            Content = "summary"
        });
        var brokenResultId = await AppendToolcallAsync(messages, "broken-result");
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = brokenResultId,
            Content = "ignored",
            IsBroken = true
        });
        var activeRunId = await AppendToolcallAsync(
            messages, "active-run", "echo", """{"text":"run"}""");
        var activeDenyId = await AppendToolcallAsync(
            messages, "active-deny", "echo", """{"text":"deny"}""");
        var messageCount = await messages.GetMessagesCountAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.RunAsync([activeRunId, staleId], cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => tools.DenyAsync([activeDenyId, staleId], cancellationToken));
        Assert.Equal(messageCount, await messages.GetMessagesCountAsync());

        var runResult = Assert.Single(
            await tools.RunAsync([brokenResultId], cancellationToken));
        var denyResult = Assert.Single(
            await tools.DenyAsync([activeDenyId], cancellationToken));
        var secondRunResult = Assert.Single(
            await tools.RunAsync([activeRunId], cancellationToken));

        Assert.Equal("ok", runResult.Content);
        Assert.Equal(ToolcallService.DeniedResult, denyResult.Content);
        Assert.Equal("run", secondRunResult.Content);
        var allMessages = await messages.GetMessagesAfterAsync(0);
        Assert.DoesNotContain(allMessages, message =>
            message.Kind == Message.MessageKind.ToolcallResult &&
            message.ToolCallId == staleId);
    }

    [Fact]
    public async Task GetPendingToolcallsReturnsOnlyActiveHistoryToolcalls()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();

        await AppendToolcallAsync(messages, "before-compact");
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.Compact,
            Content = "summary"
        });
        await AppendToolcallAsync(
            messages, "broken", isBroken: true);
        var completedId = await AppendToolcallAsync(messages, "completed");
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = completedId,
            Content = "done"
        });
        var brokenResultId = await AppendToolcallAsync(messages, "broken-result");
        await messages.AppendMessageAsync(new Message
        {
            Kind = Message.MessageKind.ToolcallResult,
            ToolCallId = brokenResultId,
            Content = "ignored",
            IsBroken = true
        });
        var activeId = await AppendToolcallAsync(messages, "active");
        var messageCount = await messages.GetMessagesCountAsync();

        var pending = (List<Message>)(await new GetPendingToolcallsCommand(messages)
            .Execute(TextWriter.Null, cancellationToken))!;

        Assert.Equal([brokenResultId, activeId],
            pending.Select(message => message.ToolCallId));
        Assert.Equal(messageCount, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task AddToolcallResultMessageAppendsResultForPendingToolcall()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var tools = provider.GetRequiredService<ToolcallService>();
        var toolCallId = await AppendToolcallAsync(messages, "external");
        var messageCount = await messages.GetMessagesCountAsync();

        var resultId = (long)(await new AddToolcallResultMessageCommand(tools).Execute(
            new AddToolcallResultMessageArgs(toolCallId, "external result"),
            TextWriter.Null, cancellationToken))!;

        var result = await messages.GetMessageByIdAsync(resultId);
        Assert.Equal(Message.MessageKind.ToolcallResult, result.Kind);
        Assert.Equal(toolCallId, result.ToolCallId);
        Assert.Equal("external result", result.Content);
        Assert.Equal(messageCount + 1, await messages.GetMessagesCountAsync());
        Assert.Empty(await messages.GetPendingToolcallsAsync());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new AddToolcallResultMessageCommand(tools).Execute(
                new AddToolcallResultMessageArgs(toolCallId, "duplicate"),
                TextWriter.Null, cancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new AddToolcallResultMessageCommand(tools).Execute(
                new AddToolcallResultMessageArgs("missing", "result"),
                TextWriter.Null, cancellationToken));
        Assert.Equal(messageCount + 1, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task RunAppendsEachResultBeforeExecutingTheNextToolcall()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var inspecting = new InspectingTool();
        await using var provider = CreateProvider(inspecting);
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["echo", "inspect"], true);
        var firstId = await AppendToolcallAsync(
            messages, "first", "echo", """{"text":"first"}""");
        var secondId = await AppendToolcallAsync(
            messages, "second", "inspect", """{"text":"second"}""");
        var firstResultWasAlreadyAppended = false;
        inspecting.OnExecute = async () =>
        {
            firstResultWasAlreadyAppended =
                await messages.HasToolcallResultAsync(firstId, 0);
        };

        var results = await tools.RunAsync([firstId, secondId], cancellationToken);

        Assert.True(firstResultWasAlreadyAppended);
        Assert.Equal(
            [firstId, secondId], results.Select(result => result.ToolCallId));
        Assert.Equal("first", results[0].Content);
        Assert.Equal("inspected", results[1].Content);
    }

    [Fact]
    public async Task BatchRunAppendsFailureResultAndContinuesAfterAnExecutionFails()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider(new FailingTool());
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var okId = await AppendToolcallAsync(messages, "run-ok", "echo", """{"text":"ok"}""");
        var failingId = await AppendToolcallAsync(
            messages, "run-fail", FailingTool.ToolName, "{}");
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>()
            .SetEnabled(["echo", FailingTool.ToolName], true);

        var results = await tools.RunAsync([okId, failingId], cancellationToken);

        Assert.Equal([okId, failingId], results.Select(result => result.ToolCallId));
        Assert.Equal("ok", results[0].Content);
        Assert.Equal(
            ToolcallService.FailedResultPrefix + FailingTool.FailureMessage,
            results[1].Content);
        Assert.True(await messages.HasToolcallResultAsync(okId, 0));
        Assert.True(await messages.HasToolcallResultAsync(failingId, 0));
        Assert.Equal(4, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task RunAppendsFailureResultsForUnknownToolsAndInvalidArguments()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var unknownId = await AppendToolcallAsync(messages, "unknown", "missing");
        var invalidId = await AppendToolcallAsync(messages, "invalid", "echo", "{");
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["echo"], true);

        var results = await tools.RunAsync(
            [unknownId, invalidId], cancellationToken);

        Assert.Equal([unknownId, invalidId], results.Select(result => result.ToolCallId));
        Assert.StartsWith(ToolcallService.FailedResultPrefix, results[0].Content);
        Assert.Contains("missing", results[0].Content);
        Assert.StartsWith(ToolcallService.FailedResultPrefix, results[1].Content);
        Assert.Equal(4, await messages.GetMessagesCountAsync());
    }

    [Fact]
    public async Task RunToolcallCommandReturnsBeforeToolFinishesAndPublishesItsResult()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var blocking = new BlockingTool
        {
            OnExecute = async cancellationToken =>
            {
                started.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
                return "finished";
            }
        };
        await using var provider = CreateProvider(blocking);
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var events = provider.GetRequiredService<TestEventOutput>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>()
            .SetEnabled([BlockingTool.ToolName], true);
        var toolCallId = await AppendToolcallAsync(
            messages, "blocking", BlockingTool.ToolName, "{}");
        events.Clear();

        var execute = new RunToolcallCommand(tools).Execute(
            new RunToolcallArgs([toolCallId]), TextWriter.Null, cancellationToken);
        var requestId = Assert.Single(await execute.WaitAsync(
            TimeSpan.FromSeconds(5), cancellationToken) as string[]
            ?? throw new InvalidOperationException(
                "RunToolcall did not return request IDs."));
        Assert.True(Guid.TryParseExact(requestId, "N", out _));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        Assert.Equal(1, await messages.GetMessagesCountAsync());

        var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new RunToolcallCommand(tools).Execute(
                new RunToolcallArgs([toolCallId]), TextWriter.Null,
                cancellationToken));
        Assert.Contains("already being executed", duplicate.Message);

        release.TrySetResult();
        await WaitForAsync(async () =>
            (await messages.GetPendingToolcallsAsync()).Count == 0,
            cancellationToken);

        var result = Assert.Single(
            await messages.GetMessagesAfterAsync(0), message =>
                message.Kind == Message.MessageKind.ToolcallResult);
        Assert.Equal(toolCallId, result.ToolCallId);
        Assert.Equal("finished", result.Content);
        Assert.True(events.TryDequeue(out var appended));
        Assert.Equal(GlobalEvent.EventKind.MessageAppended, appended.Kind);
        Assert.Equal(result.Id, appended.Message!.Id);
        Assert.Equal(requestId, appended.RequestId);
    }

    [Fact]
    public async Task RunToolcallCommandReturnsOneRequestIdPerToolcallInOrder()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var provider = CreateProvider();
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var events = provider.GetRequiredService<TestEventOutput>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>().SetEnabled(["echo"], true);
        var firstId = await AppendToolcallAsync(
            messages, "first", "echo", """{"text":"one"}""");
        var secondId = await AppendToolcallAsync(
            messages, "second", "echo", """{"text":"two"}""");
        events.Clear();

        var requestIds = (string[])(await new RunToolcallCommand(tools).Execute(
            new RunToolcallArgs([firstId, secondId]), TextWriter.Null,
            cancellationToken))!;

        Assert.Equal(2, requestIds.Length);
        Assert.All(requestIds,
            requestId => Assert.True(Guid.TryParseExact(requestId, "N", out _)));
        Assert.NotEqual(requestIds[0], requestIds[1]);
        await WaitForAsync(async () =>
            (await messages.GetPendingToolcallsAsync()).Count == 0,
            cancellationToken);
        var resultEvents = new List<GlobalEvent>();
        while (events.TryDequeue(out var ev))
        {
            if (ev.Kind == GlobalEvent.EventKind.MessageAppended &&
                ev.Message?.Kind == Message.MessageKind.ToolcallResult)
            {
                resultEvents.Add(ev);
            }
        }
        Assert.Equal([firstId, secondId],
            resultEvents.Select(ev => ev.Message!.ToolCallId));
        Assert.Equal(requestIds, resultEvents.Select(ev => ev.RequestId));
        Assert.Equal(["one", "two"],
            resultEvents.Select(ev => ev.Message!.Content));
    }

    [Fact]
    public async Task CancelPendingStopsAnInFlightRunAndAppendsOnlyTheCancelledResult()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var started = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var blocking = new BlockingTool
        {
            OnExecute = async cancellationToken =>
            {
                started.TrySetResult();
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }
                finally
                {
                    stopped.TrySetResult();
                }
                return "unreachable";
            }
        };
        await using var provider = CreateProvider(blocking);
        var file = provider.GetRequiredService<SessionFileService>();
        file.SetId(Guid.NewGuid().ToString("N"));
        var messages = provider.GetRequiredService<SessionMessageManagerService>();
        var events = provider.GetRequiredService<TestEventOutput>();
        var tools = provider.GetRequiredService<ToolcallService>();
        provider.GetRequiredService<ToolRegistry>()
            .SetEnabled([BlockingTool.ToolName], true);
        var toolCallId = await AppendToolcallAsync(
            messages, "cancel-running", BlockingTool.ToolName, "{}");
        events.Clear();

        var requestId = Assert.Single(
            await tools.QueueRunAsync([toolCallId], cancellationToken));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        var cancelled = await tools.CancelPendingAsync(cancellationToken);

        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);
        var result = Assert.Single(cancelled);
        Assert.Equal(toolCallId, result.ToolCallId);
        Assert.Equal(ToolcallService.CancelledResult, result.Content);
        Assert.True(events.TryDequeue(out var appended));
        Assert.Equal(requestId, appended.RequestId);
        var allMessages = await messages.GetMessagesAfterAsync(0);
        Assert.Equal(1, allMessages.Count(message =>
            message.Kind == Message.MessageKind.ToolcallResult));
    }

    private static async Task<string> AppendToolcallAsync(
        SessionMessageManagerService messages,
        string toolCallId,
        string functionName = "echo",
        string arguments = """{"text":"ok"}""",
        bool isBroken = false)
    {
        var message = new Message
        {
            Kind = Message.MessageKind.Toolcall,
            ToolCallId = toolCallId,
            ToolCallFuncName = functionName,
            ToolCallFuncArgs = arguments,
            IsBroken = isBroken
        };
        await messages.AppendMessageAsync(message);
        return message.ToolCallId!;
    }

    private sealed class FailingTool : ITool
    {
        public const string ToolName = "fail";
        public const string FailureMessage = "Simulated tool failure.";

        public ToolDefinition Definition { get; } = new(
            ToolName, "Always fails.", new());

        public Task<string> ExecuteAsync(JsonElement arguments,
            ToolContext context, CancellationToken cancellationToken = default)
        {
            return Task.FromException<string>(
                new InvalidOperationException(FailureMessage));
        }
    }

    private sealed class InspectingTool : ToolBase<InspectingTool.Arguments>
    {
        public sealed record Arguments(string Text);

        public Func<Task>? OnExecute { get; set; }

        public override ToolDefinition Definition { get; } = new(
            "inspect", "Inspects state during execution.",
            new System.Text.Json.Nodes.JsonObject { ["type"] = "object" });

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            if (OnExecute is not null)
            {
                await OnExecute();
            }
            return "inspected";
        }
    }

    private sealed class BlockingTool : ITool
    {
        public const string ToolName = "blocking";

        public Func<CancellationToken, Task<string>> OnExecute { get; set; } =
            _ => Task.FromResult("done");

        public ToolDefinition Definition { get; } = new(
            ToolName, "Waits for the test to release it.", new());

        public Task<string> ExecuteAsync(JsonElement arguments,
            ToolContext context, CancellationToken cancellationToken = default)
        {
            return OnExecute(cancellationToken);
        }
    }

    private static async Task WaitForAsync(Func<Task<bool>> condition,
        CancellationToken cancellationToken)
    {
        var timeout = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!await condition())
        {
            if (DateTime.UtcNow >= timeout)
            {
                throw new TimeoutException("The expected state was not reached in time.");
            }
            await Task.Delay(20, cancellationToken);
        }
    }

    public void Dispose()
    {
        _workspace.Dispose();
    }
}
