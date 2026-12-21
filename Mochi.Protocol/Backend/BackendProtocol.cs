using Mochi.Protocol.Events;
using System.Text;
using System.Text.Json;

namespace Mochi.Protocol.Backend
{
    public static class BackendProtocol
    {
        public const string ConfigEnvironmentVariable = "MOCHI_BACKEND_CONFIG";
        public const string ApiKeyEnvironmentVariable = "MOCHI_BACKEND_API_KEY";
        public const string PipeEnvironmentVariable = "MOCHI_BACKEND_PIPE";
        public const string InputHandleEnvironmentVariable = "MOCHI_BACKEND_INPUT_HANDLE";
        public const string OutputHandleEnvironmentVariable = "MOCHI_BACKEND_OUTPUT_HANDLE";

        private const string Base64Prefix = "base64:";

        public static string CreateCommand(string command, params string[] args)
        {
            var builder = new StringBuilder();
            AppendCommandLine(builder, command);
            foreach (var arg in args)
            {
                AppendCommandLine(builder, arg);
            }
            builder.Append('\n');
            return builder.ToString();
        }

        public static async Task<BackendCommand?> ReadCommandAsync(TextReader reader,
            CancellationToken cancellationToken = default)
        {
            var lines = new List<string>();
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    if (lines.Count == 0)
                    {
                        return null;
                    }
                    throw new EndOfStreamException(
                        "The command frame ended before its terminating blank line.");
                }

                if (line.Length == 0)
                {
                    if (lines.Count > 0)
                    {
                        return new BackendCommand(lines[0], lines.Skip(1).ToArray());
                    }
                    continue;
                }

                lines.Add(DecodeCommandLine(line));
            }
        }

        public static async Task WriteResultAsync<T>(TextWriter writer, T result,
            JsonSerializerOptions jsonOptions, CancellationToken cancellationToken = default)
        {
            var response = new BackendResponse<T> { Ok = 1, Result = result };
            await WriteResponseAsync(writer, response, jsonOptions, cancellationToken);
        }

        public static async Task WriteErrorAsync(TextWriter writer, Exception exception,
            JsonSerializerOptions jsonOptions, CancellationToken cancellationToken = default)
        {
            var error = BackendError.FromException(exception);
            var response = new BackendResponse<object?> { Ok = 0, Error = error };
            await WriteResponseAsync(writer, response, jsonOptions, cancellationToken);
        }

        private static async Task WriteResponseAsync<T>(TextWriter writer,
            BackendResponse<T> response, JsonSerializerOptions jsonOptions,
            CancellationToken cancellationToken)
        {
            await writer.WriteLineAsync(
                JsonSerializer.Serialize(response, jsonOptions).AsMemory(), cancellationToken);
            await writer.WriteLineAsync(cancellationToken);
            await writer.FlushAsync(cancellationToken);
        }

        public static async Task<T> ReadResultAsync<T>(TextReader reader,
            CancellationToken cancellationToken = default)
        {
            var json = await ReadMessageJsonAsync(reader, cancellationToken)
                ?? throw new EndOfStreamException(
                    "The backend exited before sending a complete response.");
            var envelope = JsonSerializer.Deserialize<BackendResponse<JsonElement>>(json)!;
            if (envelope.Type != BackendMessageTypes.Result)
            {
                throw new InvalidOperationException(
                    $"Expected a result message but received '{envelope.Type}'.");
            }
            if (envelope.Ok != 1)
            {
                var error = envelope.Error
                    ?? throw new InvalidOperationException($"Backend command failed: {json}");
                throw new BackendCommandException(error);
            }
            return envelope.Result.Deserialize<T>()!;
        }

        public static void WriteResult(TextWriter writer, object? result,
            JsonSerializerOptions jsonOptions)
        {
            var response = new BackendResponse<object?> { Ok = 1, Result = result };
            WriteFrame(writer, response, jsonOptions);
        }

        public static void WriteError(TextWriter writer, Exception exception,
            JsonSerializerOptions jsonOptions)
        {
            var response = new BackendResponse<object?>
            {
                Ok = 0,
                Error = BackendError.FromException(exception)
            };
            WriteFrame(writer, response, jsonOptions);
        }

        public static void WriteEvent(TextWriter writer, GlobalEvent ev,
            JsonSerializerOptions jsonOptions)
        {
            WriteFrame(writer, new BackendEventMessage { Event = ev }, jsonOptions);
        }

        private static void AppendCommandLine(StringBuilder builder, string line)
        {
            if (line.Length == 0 ||
                line.StartsWith(Base64Prefix, StringComparison.Ordinal) ||
                line.Contains('\r') ||
                line.Contains('\n'))
            {
                builder.Append(Base64Prefix)
                    .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(line)));
            }
            else
            {
                builder.Append(line);
            }
            builder.Append('\n');
        }

        private static string DecodeCommandLine(string line)
        {
            if (!line.StartsWith(Base64Prefix, StringComparison.Ordinal))
            {
                return line;
            }
            return Encoding.UTF8.GetString(
                Convert.FromBase64String(line[Base64Prefix.Length..]));
        }

        public static async Task<string?> ReadMessageJsonAsync(TextReader reader,
            CancellationToken cancellationToken = default)
        {
            var builder = new StringBuilder();
            var started = false;
            while (true)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    if (!started)
                    {
                        return null;
                    }
                    throw new EndOfStreamException(
                        "The backend exited before sending a complete response.");
                }

                if (line.Length == 0)
                {
                    if (started)
                    {
                        return builder.ToString();
                    }
                    continue;
                }

                if (started)
                {
                    builder.Append('\n');
                }
                builder.Append(line);
                started = true;
            }
        }

        private static void WriteFrame<T>(TextWriter writer, T message,
            JsonSerializerOptions jsonOptions)
        {
            writer.WriteLine(JsonSerializer.Serialize(message, jsonOptions));
            writer.WriteLine();
            writer.Flush();
        }
    }
}
