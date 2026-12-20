using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace Mochi.Backend.Tests;

/// <summary>
/// Minimal OpenAI-compatible HTTP endpoint. It returns a DeepSeek conversation
/// title in the last streaming chunk when the request enables title generation.
/// </summary>
internal sealed class FakeChatCompletionServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _acceptLoop;
    private readonly string _title;
    private int _requestCount;

    public FakeChatCompletionServer(string title)
    {
        _title = title;
        _listener.Start();
        BaseUrl = $"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}";
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public string BaseUrl { get; }
    public int RequestCount => Volatile.Read(ref _requestCount);
    public List<string> RequestBodies { get; } = [];
    public List<bool> TitleRequested { get; } = [];

    private async Task AcceptLoopAsync()
    {
        try
        {
            while (!_cancellation.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
                _ = Task.Run(async () => await HandleAsync(client, _cancellation.Token));
            }
        }
        catch (OperationCanceledException) when (_cancellation.IsCancellationRequested)
        {
        }
        catch (SocketException) when (_cancellation.IsCancellationRequested)
        {
        }
    }

    private async Task HandleAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using (client)
        {
            var stream = client.GetStream();
            var headers = await ReadHeadersAsync(stream, cancellationToken);
            if (headers is null)
            {
                return;
            }

            var headerLines = headers.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            var contentLength = 0;
            foreach (var line in headerLines.Skip(1))
            {
                var colon = line.IndexOf(':');
                if (colon > 0 &&
                    line[..colon].Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    contentLength = int.Parse(line[(colon + 1)..].Trim());
                }
            }

            if (headerLines.Any(line => line.Equals("Expect: 100-continue",
                    StringComparison.OrdinalIgnoreCase)))
            {
                await stream.WriteAsync("HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(),
                    cancellationToken);
            }

            var body = new byte[contentLength];
            await stream.ReadExactlyAsync(body, cancellationToken);
            var requestBody = Encoding.UTF8.GetString(body);
            using var parsed = JsonDocument.Parse(requestBody);
            var root = parsed.RootElement;
            var streamRequested = root.TryGetProperty("stream", out var streamProperty) &&
                streamProperty.ValueKind == JsonValueKind.True;
            var titleRequested = root.TryGetProperty("title", out var titleProperty) &&
                titleProperty.ValueKind == JsonValueKind.Object &&
                titleProperty.TryGetProperty("enabled", out var enabledProperty) &&
                enabledProperty.ValueKind == JsonValueKind.True;

            lock (RequestBodies)
            {
                RequestBodies.Add(requestBody);
                TitleRequested.Add(titleRequested);
            }
            Interlocked.Increment(ref _requestCount);

            if (streamRequested)
            {
                await WriteResponseAsync(stream, "text/event-stream",
                    BuildStreamingResponse(titleRequested), cancellationToken);
            }
            else
            {
                await WriteResponseAsync(stream, "application/json",
                    BuildResponse(titleRequested), cancellationToken);
            }
        }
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
            ["usage"] = new { prompt_tokens = 1, completion_tokens = 1, total_tokens = 2 }
        });
    }

    private string BuildStreamingResponse(bool titleRequested)
    {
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
                    ["delta"] = new Dictionary<string, object?>
                    {
                        ["role"] = "assistant",
                        ["content"] = "Here is a reply."
                    },
                    ["finish_reason"] = null
                }
            }
        });

        var finalDelta = new Dictionary<string, object?>();
        if (titleRequested)
        {
            finalDelta["title"] = _title;
        }
        else
        {
            finalDelta["content"] = "";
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
                    ["finish_reason"] = "stop"
                }
            }
        });

        return $"data: {contentChunk}\n\ndata: {finalChunk}\n\ndata: [DONE]\n\n";
    }

    private static async Task WriteResponseAsync(NetworkStream stream, string contentType,
        string responseBody, CancellationToken cancellationToken)
    {
        var response = Encoding.UTF8.GetBytes(responseBody);
        var responseHeaders = Encoding.ASCII.GetBytes(
            "HTTP/1.1 200 OK\r\n" +
            $"Content-Type: {contentType}; charset=utf-8\r\n" +
            $"Content-Length: {response.Length}\r\n" +
            "Connection: close\r\n\r\n");
        await stream.WriteAsync(responseHeaders, cancellationToken);
        await stream.WriteAsync(response, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task<string?> ReadHeadersAsync(NetworkStream stream,
        CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var oneByte = new byte[1];
        while (buffer.Length < 64 * 1024)
        {
            var read = await stream.ReadAsync(oneByte, cancellationToken);
            if (read == 0)
            {
                return null;
            }
            buffer.WriteByte(oneByte[0]);
            if (buffer.Length >= 4)
            {
                var bytes = buffer.GetBuffer();
                var start = (int)buffer.Length - 4;
                if (bytes[start] == '\r' && bytes[start + 1] == '\n' &&
                    bytes[start + 2] == '\r' && bytes[start + 3] == '\n')
                {
                    return Encoding.ASCII.GetString(bytes, 0, (int)buffer.Length);
                }
            }
        }
        throw new InvalidDataException("The test request headers were too large.");
    }

    public async ValueTask DisposeAsync()
    {
        _cancellation.Cancel();
        _listener.Stop();
        try
        {
            await _acceptLoop;
        }
        catch (OperationCanceledException)
        {
        }
        _cancellation.Dispose();
    }
}
