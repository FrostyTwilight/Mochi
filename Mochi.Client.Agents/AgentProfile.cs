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
        /// Tools enabled for this agent. The backend automatically runs calls to
        /// these tools and denies other registered tools.
        /// </summary>
        public IReadOnlyList<string> AllowedTools { get; init; } = [];

        /// <summary>
        /// Tools enabled for this agent whose calls are not handled by the backend.
        /// Each call is passed to <see cref="IToolPolicy.DecideAsync"/>.
        /// </summary>
        public IReadOnlyList<string> ApprovalTools { get; init; } = [];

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
