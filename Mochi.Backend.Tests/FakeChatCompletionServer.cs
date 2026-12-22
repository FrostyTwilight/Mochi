using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Mochi.Backend.Tests;

/// <summary>
/// Minimal DeepSeek chat-completions endpoint. It returns a DeepSeek conversation title
/// in the last streaming chunk when the request enables title generation.
/// </summary>
internal sealed class FakeChatCompletionServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly string _title;
    private readonly Lock _requestBodiesLock = new();
    private int _requestCount;
    private int _directPageRequestCount;
    private int _failNextRequest;
    private int _failNextRequestWithInputLimit;
    private string? _nextToolCallId;
    private string? _nextToolCallName;
    private string? _nextToolCallArguments;
    private (string ToolCallId, string FunctionName, string Arguments)[]?
        _nextToolCalls;
    private string? _nextServerToolCallsJson;
    private string? _nextAnnotationsJson;

    private FakeChatCompletionServer(WebApplication app, string title)
    {
        _app = app;
        _title = title;
    }

    public string BaseUrl { get; private set; } = "";
    public int RequestCount => Volatile.Read(ref _requestCount);
    public List<string> RequestBodies { get; } = [];
    public List<string?> AuthorizationHeaders { get; } = [];
    public List<JsonElement> FetchRequestBodies { get; } = [];
    public List<string?> FetchAuthorizationHeaders { get; } = [];
    public List<JsonElement> SearchRequestBodies { get; } = [];
    public List<string?> SearchAuthorizationHeaders { get; } = [];
    public int DirectPageRequestCount => Volatile.Read(ref _directPageRequestCount);
    public string? DirectPageAuthorizationHeader { get; private set; }
    public List<bool> TitleRequested { get; } = [];
    public TimeSpan StreamDelay { get; set; }
    public string? StreamingReasoningContent { get; set; }
    public TaskCompletionSource? StreamingGate { get; set; }
    public TaskCompletionSource? NonStreamingGate { get; set; }
    public string? FinalFinishReason { get; set; } = "stop";

    public void FailNextRequest()
    {
        Interlocked.Exchange(ref _failNextRequest, 1);
    }

    public void FailNextRequestWithInputLimit()
    {
        Interlocked.Exchange(ref _failNextRequestWithInputLimit, 1);
    }

    public void ReturnToolCallOnce(string toolCallId,
        string functionName = "echo",
        string arguments = """{"text":"hello"}""")
    {
        Volatile.Write(ref _nextToolCallId, toolCallId);
        Volatile.Write(ref _nextToolCallName, functionName);
        Volatile.Write(ref _nextToolCallArguments, arguments);
    }

    public void ReturnToolCallsOnce(
        params (string ToolCallId, string FunctionName, string Arguments)[] calls)
    {
        Volatile.Write(ref _nextToolCalls, calls);
    }

    public void ReturnServerToolsOnce(string serverToolCallsJson,
        string annotationsJson)
    {
        Volatile.Write(ref _nextServerToolCallsJson, serverToolCallsJson);
        Volatile.Write(ref _nextAnnotationsJson, annotationsJson);
    }

    public static async Task<FakeChatCompletionServer> StartAsync(string title)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        var server = new FakeChatCompletionServer(app, title);
        app.MapPost("/chat/completions", server.HandleAsync);
        app.MapPost("/v1/chat/completions", server.HandleAsync);
        app.MapPost("/v1/tools/fetch", server.HandleFetchAsync);
        app.MapPost("/v1/tools/search", server.HandleSearchAsync);
        app.MapGet("/page", server.HandlePageAsync);
        await app.StartAsync();
        server.BaseUrl = app.Urls.Single();
        return server;
    }

    private async Task HandleFetchAsync(HttpContext context)
    {
        using var document = await JsonDocument.ParseAsync(context.Request.Body,
            cancellationToken: context.RequestAborted);
        lock (_requestBodiesLock)
        {
            FetchRequestBodies.Add(document.RootElement.Clone());
            FetchAuthorizationHeaders.Add(
                context.Request.Headers.Authorization.ToString());
        }
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            title = "Example article",
            content = "# Example article\n\nFetch API content."
        }), context.RequestAborted);
    }

    private async Task HandleSearchAsync(HttpContext context)
    {
        using var document = await JsonDocument.ParseAsync(context.Request.Body,
            cancellationToken: context.RequestAborted);
        lock (_requestBodiesLock)
        {
            SearchRequestBodies.Add(document.RootElement.Clone());
            SearchAuthorizationHeaders.Add(
                context.Request.Headers.Authorization.ToString());
        }
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsync(JsonSerializer.Serialize(new
        {
            results = new[]
            {
                new
                {
                    title = "DeepSeek V4",
                    url = "https://example.com/result",
                    snippet = "DeepSeek snippet",
                    summary = "DeepSeek summary",
                    date = "2026-01-02T03:04:05+00:00"
                }
            }
        }), context.RequestAborted);
    }

    private async Task HandlePageAsync(HttpContext context)
    {
        Interlocked.Increment(ref _directPageRequestCount);
        DirectPageAuthorizationHeader =
            context.Request.Headers.Authorization.ToString();
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(
            "Local page body.", context.RequestAborted);
    }

    private async Task HandleAsync(HttpContext context)
    {
        using var document = await JsonDocument.ParseAsync(context.Request.Body,
            cancellationToken: context.RequestAborted);
        var root = document.RootElement;
        var streamRequested = root.TryGetProperty("stream", out var streamProperty) &&
            streamProperty.ValueKind == JsonValueKind.True;
        var titleRequested = root.TryGetProperty("title", out var titleProperty) &&
            titleProperty.ValueKind == JsonValueKind.Object &&
            titleProperty.TryGetProperty("enabled", out var enabledProperty) &&
            enabledProperty.ValueKind == JsonValueKind.True;

        lock (_requestBodiesLock)
        {
            RequestBodies.Add(root.GetRawText());
            AuthorizationHeaders.Add(context.Request.Headers.Authorization.ToString());
            TitleRequested.Add(titleRequested);
        }
        Interlocked.Increment(ref _requestCount);
        var toolCallId = streamRequested
            ? Interlocked.Exchange(ref _nextToolCallId, null)
            : null;
        var toolCallName = toolCallId is null
            ? null
            : Interlocked.Exchange(ref _nextToolCallName, null);
        var toolCallArguments = toolCallId is null
            ? null
            : Interlocked.Exchange(ref _nextToolCallArguments, null);
        var multipleToolCalls = streamRequested
            ? Interlocked.Exchange(ref _nextToolCalls, null)
            : null;
        var toolCalls = multipleToolCalls ?? (toolCallId is null
            ? null
            : [(toolCallId, toolCallName!, toolCallArguments!)]);
        var serverToolCallsJson = streamRequested
            ? Interlocked.Exchange(ref _nextServerToolCallsJson, null)
            : null;
        var annotationsJson = streamRequested
            ? Interlocked.Exchange(ref _nextAnnotationsJson, null)
            : null;

        if (Interlocked.Exchange(ref _failNextRequest, 0) != 0)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{"error":{"message":"Simulated chat failure."}}""",
                context.RequestAborted);
            return;
        }

        if (Interlocked.Exchange(ref _failNextRequestWithInputLimit, 0) != 0)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{"error":{"message":"This model's maximum context length is 131072 tokens. However, you requested 131080 tokens (131080 in the messages, 0 in the completion).","type":"invalid_request_error","param":null,"code":"context_length_exceeded"}}""",
                context.RequestAborted);
            return;
        }

        if (streamRequested && StreamingGate is { } streamingGate)
        {
            await streamingGate.Task.WaitAsync(context.RequestAborted);
        }

        if (streamRequested && StreamDelay > TimeSpan.Zero)
        {
            var (contentChunk, finalChunk) =
                BuildStreamingChunks(titleRequested, toolCalls,
                    serverToolCallsJson, annotationsJson);
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync(
                $"data: {contentChunk}\n\n", context.RequestAborted);
            await context.Response.Body.FlushAsync(context.RequestAborted);
            try
            {
                await Task.Delay(StreamDelay, context.RequestAborted);
            }
            catch (OperationCanceledException)
                when (context.RequestAborted.IsCancellationRequested)
            {
                return;
            }
            await context.Response.WriteAsync(
                $"data: {finalChunk}\n\ndata: {BuildUsageChunk()}\n\ndata: [DONE]\n\n",
                context.RequestAborted);
            return;
        }

        if (!streamRequested && NonStreamingGate is { } gate)
        {
            await gate.Task.WaitAsync(context.RequestAborted);
        }

        context.Response.ContentType = streamRequested
            ? "text/event-stream"
            : "application/json";
        await context.Response.WriteAsync(streamRequested
            ? BuildStreamingResponse(titleRequested, toolCalls,
                serverToolCallsJson, annotationsJson)
            : BuildResponse(titleRequested), context.RequestAborted);
    }

    private string BuildResponse(bool titleRequested)
    {
        var message = new Dictionary<string, object?>
        {
            ["role"] = "assistant",
            ["content"] = "Here is a reply."
        };
        if (titleRequested)
        {
            message["title"] = _title;
        }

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
                    ["finish_reason"] = "stop"
                }
            },
            ["usage"] = BuildUsage()
        });
    }

    private string BuildStreamingResponse(bool titleRequested,
        (string ToolCallId, string FunctionName, string Arguments)[]? toolCalls,
        string? serverToolCallsJson, string? annotationsJson)
    {
        var (contentChunk, finalChunk) =
            BuildStreamingChunks(titleRequested, toolCalls,
                serverToolCallsJson, annotationsJson);
        return $"data: {contentChunk}\n\ndata: {finalChunk}\n\n" +
            $"data: {BuildUsageChunk()}\n\ndata: [DONE]\n\n";
    }

    private (string ContentChunk, string FinalChunk) BuildStreamingChunks(
        bool titleRequested,
        (string ToolCallId, string FunctionName, string Arguments)[]? toolCalls,
        string? serverToolCallsJson, string? annotationsJson)
    {
        var hasToolCalls = toolCalls is { Length: > 0 };
        var delta = new Dictionary<string, object?>
        {
            ["role"] = "assistant"
        };
        if (!string.IsNullOrEmpty(StreamingReasoningContent))
        {
            delta["reasoning_content"] = StreamingReasoningContent;
        }
        if (!hasToolCalls)
        {
            delta["content"] = "Here is a reply.";
        }
        else
        {
            delta["tool_calls"] = toolCalls!.Select((call, index) =>
                new Dictionary<string, object?>
                {
                    ["index"] = index,
                    ["id"] = call.ToolCallId,
                    ["type"] = "function",
                    ["function"] = new Dictionary<string, object?>
                    {
                        ["name"] = call.FunctionName,
                        ["arguments"] = call.Arguments
                    }
                }).ToArray();
        }
        var contentChunk = JsonSerializer.Serialize(new Dictionary<string, object?>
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
                    ["finish_reason"] = null
                }
            }
        });

        var finalDelta = new Dictionary<string, object?>();
        if (titleRequested)
        {
            finalDelta["title"] = _title;
        }
        else if (!hasToolCalls)
        {
            finalDelta["content"] = "";
        }
        if (serverToolCallsJson is not null)
        {
            finalDelta["server_tool_calls"] =
                JsonSerializer.Deserialize<JsonElement>(serverToolCallsJson);
        }
        if (annotationsJson is not null)
        {
            finalDelta["annotations"] =
                JsonSerializer.Deserialize<JsonElement>(annotationsJson);
        }
        var finalChunk = JsonSerializer.Serialize(new Dictionary<string, object?>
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
                    ["delta"] = finalDelta,
                    ["finish_reason"] = hasToolCalls
                        ? "tool_calls"
                        : FinalFinishReason
                }
            }
        });

        return (contentChunk, finalChunk);
    }

    private string BuildUsageChunk()
    {
        return JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["id"] = "chatcmpl-test",
            ["object"] = "chat.completion.chunk",
            ["created"] = 1,
            ["model"] = "deepseek-flash",
            ["choices"] = Array.Empty<object>(),
            ["usage"] = BuildUsage()
        });
    }

    private static object BuildUsage()
    {
        return new
        {
            prompt_tokens = 1,
            completion_tokens = 1,
            total_tokens = 2,
            prompt_cache_hit_tokens = 0,
            prompt_cache_miss_tokens = 1,
            prompt_tokens_details = new { cached_tokens = 0 },
            completion_tokens_details = new { reasoning_tokens = 0 }
        };
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
