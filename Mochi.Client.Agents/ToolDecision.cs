namespace Mochi.Client.Agents
{
    public enum ToolDecisionKind
    {
        Run,
        Deny
    }

    public sealed class ToolDecision
    {
        private ToolDecision(ToolDecisionKind kind)
        {
            Kind = kind;
        }

        public ToolDecisionKind Kind { get; }

        public static ToolDecision Run { get; } =
            new(ToolDecisionKind.Run);
        public static ToolDecision Deny { get; } =
            new(ToolDecisionKind.Deny);
    }
}
