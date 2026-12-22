using Mochi.Protocol.Events;

namespace Mochi.Client.Agents
{
    public enum AgentEventKind
    {
        RunStarted,
        StepStarted,
        BackendEvent,
        ToolCallDecided,
        ToolCallCompleted,
        ToolCallCancelled,
        RunCompleted,
        RunFailed,
        RunCancelled,
        RunPaused
    }

    public sealed class AgentEvent
    {
        public required AgentEventKind Kind { get; init; }
        public required Guid RunId { get; init; }
        public required string SessionId { get; init; }
        public int Step { get; init; }
        public GlobalEvent? BackendEvent { get; init; }
        public AgentToolCall? ToolCall { get; init; }
        public ToolDecision? Decision { get; init; }
        public AgentToolResult? ToolResult { get; init; }
        public AgentRunResult? Result { get; init; }
    }
}
