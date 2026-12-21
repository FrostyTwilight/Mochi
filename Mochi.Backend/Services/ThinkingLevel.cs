using DeepSeek.Chat;

namespace Mochi.Backend.Services
{
    internal static class ThinkingLevel
    {
        public const ChatReasoningEffort Default = ChatReasoningEffort.Low;

        public static ChatReasoningEffort Parse(string? value)
        {
            return value?.ToLowerInvariant() switch
            {
                null => Default,
                "low" => ChatReasoningEffort.Low,
                "high" => ChatReasoningEffort.High,
                "max" => ChatReasoningEffort.Max,
                "none" => ChatReasoningEffort.None,
                _ => throw new ArgumentException(
                    "Thinking level must be low, high, max, or none.", nameof(value))
            };
        }
    }
}
