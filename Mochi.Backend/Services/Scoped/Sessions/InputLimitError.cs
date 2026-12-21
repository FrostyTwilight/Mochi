using DeepSeek;
using System.Text.Json;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal static class InputLimitError
    {
        public static bool IsExceeded(Exception exception)
        {
            if (exception is not DeepSeekException error ||
                error.Status is not (400 or 413))
            {
                return false;
            }
            if (ContainsLimitMessage(error.Message))
            {
                return true;
            }
            if (string.IsNullOrWhiteSpace(error.ResponseContent))
            {
                return false;
            }

            try
            {
                using var document = JsonDocument.Parse(error.ResponseContent);
                if (!document.RootElement.TryGetProperty("error", out var body) ||
                    body.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }
                if (body.TryGetProperty("code", out var code) &&
                    string.Equals(code.GetString(), "context_length_exceeded",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
                return body.TryGetProperty("message", out var message) &&
                    ContainsLimitMessage(message.GetString());
            }
            catch (JsonException)
            {
                return false;
            }
        }

        private static bool ContainsLimitMessage(string? message)
        {
            return message is not null &&
                (message.Contains("maximum context length", StringComparison.OrdinalIgnoreCase) ||
                 message.Contains("context length exceeded", StringComparison.OrdinalIgnoreCase));
        }
    }
}
