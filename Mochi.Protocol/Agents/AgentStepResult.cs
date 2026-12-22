using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;

namespace Mochi.Protocol.Agents
{
    public enum AgentStepOutcome
    {
        Continuing,
        WaitingForTools,
        Completed,
        MaxStepsReached,
        Failed,
        Paused
    }

    public enum AgentToolActionKind
    {
        Run,
        Deny,
        Cancelled
    }

    public sealed class AgentToolAction
    {
        public string ToolCallId { get; set; } = "";
        public string ToolName { get; set; } = "";
        public string ToolArguments { get; set; } = "";
        public AgentToolActionKind Kind { get; set; }
        public Message? Result { get; set; }
    }

    public sealed class AgentStepResult
    {
        public AgentStepOutcome Outcome { get; set; }
        public int Step { get; set; }
        public string? Text { get; set; }
        public string? FinishReason { get; set; }
        public BackendError? Error { get; set; }
        public Message[] PendingToolCalls { get; set; } = [];
        public AgentToolAction[] ToolActions { get; set; } = [];
    }
}
