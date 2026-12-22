namespace Mochi.Client.Agents
{
    public enum ToolDecisionKind
    {
        Run,
        Deny,
        ExternalResult
    }

    public sealed class ToolDecision
    {
        private ToolDecision(ToolDecisionKind kind, string? content)
        {
            Kind = kind;
            Content = content;
        }

        public ToolDecisionKind Kind { get; }
        public string? Content { get; }

        public static ToolDecision Run { get; } =
            new(ToolDecisionKind.Run, null);
        public static ToolDecision Deny { get; } =
            new(ToolDecisionKind.Deny, null);

        public static ToolDecision ExternalResult(string content)
        {
            ArgumentNullException.ThrowIfNull(content);
            return new(ToolDecisionKind.ExternalResult, content);
        }
    }
}
