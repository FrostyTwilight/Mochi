using Mochi.Protocol.Agents;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class LocalWebToolTests
{
    [Fact]
    public async Task LocalWebToolsCallTheExpectedEndpointsAndReturnContent()
    {
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);

        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "SetAgentToolDefaults",
            """{"Allow":["deepseek_read_url_local","deepseek_web_search_local","webfetch"]}""");
        model.ReturnToolCallsOnce(
            ("call_read_url", "deepseek_read_url_local",
                """{"url":"https://example.com/article"}"""),
            ("call_search", "deepseek_web_search_local",
                """{"query":"DeepSeek V4"}"""),
            ("call_webfetch", "webfetch",
                JsonSerializer.Serialize(new { url = model.BaseUrl + "/page" })));

        var step = (await SendOkAsync(backend, "StepAgent",
                "Use the web tools.", "low", "4"))
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.Continuing, step.Outcome);
        Assert.Equal(
            [
                "# Example article\n\nFetch API content.",
                "- [DeepSeek V4](https://example.com/result) — " +
                    "DeepSeek summary (2026-01-02T03:04:05+00:00)",
                "Local page body."
            ],
            step.ToolActions.Select(action => action.Result!.Content));

        var fetchRequest = Assert.Single(model.FetchRequestBodies);
        Assert.Equal("https://example.com/article",
            fetchRequest.GetProperty("url").GetString());
        Assert.Equal("""{"url":"https://example.com/article"}""",
            fetchRequest.GetRawText());
        Assert.Equal("Bearer sk-test",
            Assert.Single(model.FetchAuthorizationHeaders));

        var searchRequest = Assert.Single(model.SearchRequestBodies);
        Assert.Equal("DeepSeek V4", searchRequest.GetProperty("query").GetString());
        Assert.Equal("""{"query":"DeepSeek V4"}""", searchRequest.GetRawText());
        Assert.Equal("Bearer sk-test",
            Assert.Single(model.SearchAuthorizationHeaders));

        Assert.Equal(1, model.DirectPageRequestCount);
        Assert.Equal("", model.DirectPageAuthorizationHeader);

        using var request = JsonDocument.Parse(model.RequestBodies[0]);
        var declaredTools = request.RootElement.GetProperty("tools")
            .EnumerateArray().ToArray();
        Assert.Contains(declaredTools, tool =>
            tool.GetProperty("type").GetString() == "function" &&
            tool.GetProperty("function").GetProperty("name").GetString() ==
                "deepseek_read_url_local");
        Assert.Contains(declaredTools, tool =>
            tool.GetProperty("type").GetString() == "function" &&
            tool.GetProperty("function").GetProperty("name").GetString() ==
                "deepseek_web_search_local");
        Assert.Contains(declaredTools, tool =>
            tool.GetProperty("type").GetString() == "function" &&
            tool.GetProperty("function").GetProperty("name").GetString() ==
                "webfetch");

        var completed = (await SendOkAsync(backend, "StepAgent"))
            .Deserialize<AgentStepResult>()!;
        Assert.Equal(AgentStepOutcome.Completed, completed.Outcome);
        Assert.Equal(2, model.RequestCount);
    }

    [Fact]
    public async Task WebFetchReportsANonSuccessStatusAsAToolFailure()
    {
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "SetAgentToolDefaults",
            """{"Allow":["webfetch"]}""");
        model.ReturnToolCallOnce("call_webfetch", "webfetch",
            JsonSerializer.Serialize(new { url = model.BaseUrl + "/missing" }));

        var step = (await SendOkAsync(backend, "StepAgent",
                "Fetch the missing page.", "low", "4"))
            .Deserialize<AgentStepResult>()!;

        Assert.Equal(AgentStepOutcome.Continuing, step.Outcome);
        var result = Assert.Single(step.ToolActions).Result!;
        Assert.Contains("Tool execution failed:", result.Content);
        Assert.Contains("404", result.Content);
    }

    private static async Task<JsonElement> SendOkAsync(BackendProcess backend,
        string command, params string[] args)
    {
        var response = await backend.SendAsync(command, args);
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result");
    }
}
