namespace Mochi.Client.Agents
{
    public enum AgentRunOutcome
    {
        Completed,
        MaxStepsReached,
        Cancelled,
        Failed,
        Paused
    }

    public sealed class AgentRunResult
    {
        public required Guid RunId { get; init; }
        public required string SessionId { get; init; }
        public required AgentRunOutcome Outcome { get; init; }
        public int Steps { get; init; }
        public string? Text { get; init; }
        public string? FinishReason { get; init; }
        public Exception? Error { get; init; }
    }
}
