using Mochi.Backend.Commands;
using Mochi.Backend.Services;
using System.Reflection;

namespace Mochi.Backend.Tests;

public sealed class HotBackendIntegrationTests
{
    [Fact]
    public async Task HotStateIsReportedAndBlocksOpeningOrCreatingSessions()
    {
        using var workspace = new TestWorkspace();
        await using var backend = BackendProcess.Start(workspace);
        var initial = await backend.SendAsync("GetBackendStatus");
        Assert.False(initial.GetProperty("result")
            .GetProperty("IsHot").GetBoolean());

        var first = GetSessionId(await backend.SendAsync("CreateSession"));
        var second = GetSessionId(await backend.SendAsync("CreateSession"));
        Assert.NotEqual(first, second);
        Assert.Equal(1, (await backend.SendAsync("AddUserText", "kept cold"))
            .GetProperty("ok").GetInt32());
        var cold = await backend.SendAsync("GetBackendStatus");
        Assert.False(cold.GetProperty("result").GetProperty("IsHot").GetBoolean());
        Assert.Equal(second, cold.GetProperty("result")
            .GetProperty("SessionId").GetString());

        Assert.Equal(1, (await backend.SendAsync("StopFrame"))
            .GetProperty("ok").GetInt32());
        var hot = await backend.SendAsync("GetBackendStatus");
        Assert.True(hot.GetProperty("result").GetProperty("IsHot").GetBoolean());
        Assert.Equal(second, hot.GetProperty("result")
            .GetProperty("SessionId").GetString());

        var openFailure = await backend.SendAsync("OpenSession", first);
        Assert.Equal(0, openFailure.GetProperty("ok").GetInt32());
        Assert.Contains("hot",
            openFailure.GetProperty("error").GetProperty("Message").GetString(),
            StringComparison.OrdinalIgnoreCase);
        var createFailure = await backend.SendAsync("CreateSession");
        Assert.Equal(0, createFailure.GetProperty("ok").GetInt32());

        var after = await backend.SendAsync("GetBackendStatus");
        Assert.True(after.GetProperty("result").GetProperty("IsHot").GetBoolean());
        Assert.Equal(second, after.GetProperty("result")
            .GetProperty("SessionId").GetString());
        Assert.Equal(second, (await backend.SendAsync("GetSessionId"))
            .GetProperty("result").GetString());
    }

    [Fact]
    public async Task FailedConversationCommandStillMarksBackendHot()
    {
        using var workspace = new TestWorkspace();
        await using var backend = BackendProcess.Start(workspace);

        var response = await backend.SendAsync("QueueRunFrame");

        Assert.Equal(0, response.GetProperty("ok").GetInt32());
        var status = await backend.SendAsync("GetBackendStatus");
        Assert.True(status.GetProperty("result").GetProperty("IsHot").GetBoolean());
        Assert.Equal(0, (await backend.SendAsync("CreateSession"))
            .GetProperty("ok").GetInt32());
    }

    [Fact]
    public void HotCommandsAreMarkedOnTheirCommandAttributes()
    {
        var commands = typeof(CommandExecutorService).Assembly.GetTypes()
            .SelectMany(type => type.GetCustomAttributes<CommandAttribute>()
                .Select(attribute => (attribute.Name, attribute.Hot)))
            .ToDictionary(item => item.Name, item => item.Hot);
        string[] hot =
        [
            "QueueRunFrame", "UserAsk", "RunToolcall", "DenyToolcall",
            "CancelToolcalls", "AddToolcallResultMessage", "EnableTool",
            "DisableTool", "StopFrame", "TemporaryChat", "StepAgent",
            "RunAgentStep", "PauseAgent", "StopAgent",
            "SetAgentToolDefaults", "SetAgentTools",
            "SetAgentAllowedTools", "SetAgentDeniedTools"
        ];
        string[] cold =
        [
            "OpenSession", "CreateSession", "AddUserText", "GetMessages",
            "AddSystemText", "AddAssistantText", "GetBackendStatus",
            "GetSessionId", "GetPendingToolcalls", "GetFrameStatus",
            "GetAgentToolDefaults"
        ];

        Assert.All(hot, name => Assert.True(commands[name]));
        Assert.All(cold, name => Assert.False(commands[name]));
    }

    private static string GetSessionId(System.Text.Json.JsonElement response)
    {
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result").GetString()
            ?? throw new InvalidOperationException("The backend returned no session id.");
    }
}
