namespace Mochi.Client.Agents
{
    public sealed class AgentProfile
    {
        /// <summary>
        /// Added as a system message when a run creates a new session.
        /// Existing sessions keep their persisted history unchanged.
        /// </summary>
        public string? Instructions { get; init; }

        /// <summary>
        /// Tools enabled for this agent. The loop only allows these tool calls;
        /// other pending calls are denied without consulting the policy.
        /// </summary>
        public IReadOnlyList<string> AllowedTools { get; init; } = [];

        /// <summary>
        /// Reasoning effort passed to QueueRunFrame.
        /// </summary>
        public string Thinking { get; init; } = "low";

        /// <summary>
        /// Maximum number of model frames in one run.
        /// </summary>
        public int MaxSteps { get; init; } = 32;
    }
}
