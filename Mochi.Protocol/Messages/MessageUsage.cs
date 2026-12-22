namespace Mochi.Protocol.Messages
{
    public sealed class MessageUsage
    {
        public int PromptTokens { get; set; }
        public int CompletionTokens { get; set; }
        public int TotalTokens { get; set; }
        public int? PromptCacheHitTokens { get; set; }
        public int? PromptCacheMissTokens { get; set; }
        public MessageTokenDetails? PromptTokensDetails { get; set; }
        public MessageTokenDetails? CompletionTokensDetails { get; set; }
        public Dictionary<string, long>? ServerToolUse { get; set; }
    }

    public sealed class MessageTokenDetails
    {
        public int? ReasoningTokens { get; set; }
        public int? CachedTokens { get; set; }
        public int? SafetyTokens { get; set; }
        public int? ThinkingTokens { get; set; }
    }
}
