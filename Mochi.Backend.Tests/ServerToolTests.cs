using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class ServerToolTests
{
    private const string ServerToolCallsJson = """
        [
          {
            "index": 0,
            "reasoning_content": "",
            "calls": [
              {
                "index": 0,
                "id": "srvtoolu_test",
                "type": "deepseek_web_search",
                "kind": "search",
                "action": { "type": "search", "queries": ["DeepSeek"] },
                "status": "completed",
                "sources": [
                  {
                    "type": "url",
                    "url": "https://example.com/result",
                    "title": "Example result",
                    "snippet": "Example snippet"
                  }
                ]
              }
            ]
          }
        ]
        """;

    private const string AnnotationsJson = """
        [
          {
            "type": "url_citation",
            "url_citation": {
              "url": "https://example.com/result",
              "title": "Example result",
              "start_index": 0,
              "end_index": 9
            }
          }
        ]
        """;

    [Fact]
    public async Task ServerToolsAreDeclaredPersistedAndReplayed()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);

        await SendOkAsync(backend, "CreateSession");
        await SendOkAsync(backend, "EnableTool", "echo");
        await SendOkAsync(backend, "SetAgentToolDefaults",
            """{"Allow":["deepseek_web_search","deepseek_read_url"]}""");
        model.ReturnServerToolsOnce(ServerToolCallsJson, AnnotationsJson);

        await SendOkAsync(backend, "UserAsk", "Search for DeepSeek");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);

        using (var request = JsonDocument.Parse(model.RequestBodies[0]))
        {
            var tools = request.RootElement.GetProperty("tools")
                .EnumerateArray().ToArray();
            Assert.Contains(tools, tool =>
                tool.GetProperty("type").GetString() == "deepseek_web_search" &&
                !tool.TryGetProperty("function", out _));
            Assert.Contains(tools, tool =>
                tool.GetProperty("type").GetString() == "deepseek_read_url" &&
                !tool.TryGetProperty("function", out _));
            Assert.Contains(tools, tool =>
                tool.GetProperty("type").GetString() == "function" &&
                tool.GetProperty("function").GetProperty("name").GetString() == "echo");
        }

        var messages = await GetMessagesAsync(backend);
        var serverToolCall = Assert.Single(messages, message =>
            message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.ServerToolCall);
        Assert.Contains("srvtoolu_test",
            serverToolCall.GetProperty("Content").GetString());
        var annotation = Assert.Single(messages, message =>
            message.GetProperty("Kind").GetInt32() ==
                (int)Message.MessageKind.Annotation);
        Assert.Contains("url_citation", annotation.GetProperty("Content").GetString());

        await SendOkAsync(backend, "UserAsk", "What did you find?");
        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);

        Assert.Equal(2, model.RequestCount);
        using (var request = JsonDocument.Parse(model.RequestBodies[1]))
        {
            var tools = request.RootElement.GetProperty("tools")
                .EnumerateArray().ToArray();
            Assert.Contains(tools, tool =>
                tool.GetProperty("type").GetString() == "deepseek_web_search");
            Assert.Contains(tools, tool =>
                tool.GetProperty("type").GetString() == "deepseek_read_url");

            var history = request.RootElement.GetProperty("messages")
                .EnumerateArray().ToArray();
            var assistant = Assert.Single(history, message =>
                message.GetProperty("role").GetString() == "assistant" &&
                message.TryGetProperty("server_tool_calls", out _));
            Assert.Contains("srvtoolu_test",
                assistant.GetProperty("server_tool_calls").GetRawText());
            Assert.Contains("url_citation",
                assistant.GetProperty("annotations").GetRawText());
        }
    }

    private static async Task<JsonElement> SendOkAsync(BackendProcess backend,
        string command, params string[] args)
    {
        var response = await backend.SendAsync(command, args);
        Assert.Equal(1, response.GetProperty("ok").GetInt32());
        return response.GetProperty("result");
    }

    private static async Task<JsonElement[]> GetMessagesAsync(BackendProcess backend)
    {
        var result = await SendOkAsync(backend, "GetMessages", "0", "100");
        return result.EnumerateArray().Select(message => message.Clone()).ToArray();
    }

    private static async Task WaitForEventAsync(BackendProcess backend,
        GlobalEvent.EventKind kind, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var events = await backend.DrainEventsAsync();
            if (events.Any(ev =>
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
