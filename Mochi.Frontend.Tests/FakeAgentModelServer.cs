using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Mochi.Frontend.Tests;

/// <summary>A minimal streaming chat-completions server used by the real-Agent UI test.</summary>
internal sealed class FakeAgentModelServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Lock _gate = new();
    private readonly List<string> _requestBodies = [];

    private FakeAgentModelServer(WebApplication app)
    {
        _app = app;
    }

    public string BaseUrl { get; private set; } = "";

    public string[] RequestBodies
    {
        get
        {
            lock (_gate)
            {
                return [.. _requestBodies];
            }
        }
    }

    public static async Task<FakeAgentModelServer> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var server = new FakeAgentModelServer(app);
        app.MapPost("/chat/completions", server.HandleAsync);
        app.MapPost("/v1/chat/completions", server.HandleAsync);
        await app.StartAsync();
        server.BaseUrl = app.Urls.Single();
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var reader = new StreamReader(context.Request.Body, Encoding.UTF8);
        var body = await reader.ReadToEndAsync(context.RequestAborted);
        lock (_gate)
        {
            _requestBodies.Add(body);
        }

        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        var hasToolResult = root.TryGetProperty("messages", out var messages) &&
            messages.EnumerateArray().Any(message =>
                message.TryGetProperty("role", out var role) && role.GetString() == "tool");
        var stream = root.TryGetProperty("stream", out var streamNode) &&
            streamNode.ValueKind == JsonValueKind.True;
        if (!stream)
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(BuildNonStreamingResponse(hasToolResult),
                context.RequestAborted);
            return;
        }

        context.Response.ContentType = "text/event-stream; charset=utf-8";
        var first = hasToolResult ? TextStartChunk() : ToolCallStartChunk();
        var final = hasToolResult ? FinishChunk("stop") : FinishChunk("tool_calls");
        await context.Response.WriteAsync(
            $"data: {first}\n\ndata: {final}\n\ndata: {UsageChunk()}\n\ndata: [DONE]\n\n",
            context.RequestAborted);
    }

    private static string ToolCallStartChunk() => Chunk(new Dictionary<string, object?>
    {
        ["role"] = "assistant",
        ["reasoning_content"] = "先读取工作区里的 note.txt，再回答。",
        ["tool_calls"] = new[]
        {
            new Dictionary<string, object?>
            {
                ["index"] = 0,
                ["id"] = "call_read_note",
                ["type"] = "function",
                ["function"] = new Dictionary<string, object?>
                {
                    ["name"] = "read",
                    ["arguments"] = """{"path":"note.txt"}"""
                }
            }
        }
    }, null);

    private static string TextStartChunk() => Chunk(new Dictionary<string, object?>
    {
        ["role"] = "assistant",
        ["reasoning_content"] = "根据文件内容整理回答。",
        ["content"] = "已读取工作区文件。"
    }, null);

    private static string FinishChunk(string reason) =>
        Chunk(new Dictionary<string, object?>(), reason);

    private static string Chunk(object delta, string? finishReason) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = "chatcmpl-test",
            ["object"] = "chat.completion.chunk",
            ["created"] = 1,
            ["model"] = "deepseek-flash",
            ["choices"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["index"] = 0,
                    ["delta"] = delta,
                    ["finish_reason"] = finishReason
                }
            }
        });

    private static string UsageChunk() => JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["id"] = "chatcmpl-test",
        ["object"] = "chat.completion.chunk",
        ["created"] = 1,
        ["model"] = "deepseek-flash",
        ["choices"] = Array.Empty<object>(),
        ["usage"] = new
        {
            prompt_tokens = 1,
            completion_tokens = 1,
            total_tokens = 2
        }
    });

    private static string BuildNonStreamingResponse(bool hasToolResult)
    {
        var message = hasToolResult
            ? new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["content"] = "已读取工作区文件。"
            }
            : new Dictionary<string, object?>
            {
                ["role"] = "assistant",
                ["content"] = null,
                ["tool_calls"] = new[]
                {
                    new Dictionary<string, object?>
                    {
                        ["id"] = "call_read_note",
                        ["type"] = "function",
                        ["function"] = new Dictionary<string, object?>
                        {
                            ["name"] = "read",
                            ["arguments"] = """{"path":"note.txt"}"""
                        }
                    }
                }
            };
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = "chatcmpl-test",
            ["object"] = "chat.completion",
            ["created"] = 1,
            ["model"] = "deepseek-flash",
            ["choices"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["index"] = 0,
                    ["message"] = message,
                    ["finish_reason"] = hasToolResult ? "stop" : "tool_calls"
                }
            },
            ["usage"] = new
            {
                prompt_tokens = 1,
                completion_tokens = 1,
                total_tokens = 2
            }
        });
    }
}
