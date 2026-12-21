namespace Mochi.Client.Agents
{
    public sealed class AgentRunRequest
    {
        /// <summary>
        /// An existing session to open. When null, the run creates a new session.
        /// </summary>
        public string? SessionId { get; init; }

        public required string Prompt { get; init; }
        public required AgentProfile Profile { get; init; }

        /// <summary>
        /// Decides what to do with allowed tool calls. When null, all tool calls are denied.
        /// </summary>
        public IToolPolicy? ToolPolicy { get; init; }

        public IAgentObserver? Observer { get; init; }
    }
}
