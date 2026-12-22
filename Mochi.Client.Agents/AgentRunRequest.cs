using Mochi.Client.Sessions;

namespace Mochi.Client.Agents
{
    public sealed class AgentRunRequest
    {
        /// <summary>
        /// An existing session to open. When null, the run creates a new session.
        /// </summary>
        public string? SessionId { get; init; }

        /// <summary>
        /// The backend configuration profile to use when this run has to open or
        /// create a session. When null, the session runtime's default profile is used.
        /// A session that is already bound to another profile cannot be reopened with it.
        /// </summary>
        public BackendProfile? BackendProfile { get; init; }

        public required string Prompt { get; init; }
        public required AgentProfile Profile { get; init; }

        /// <summary>
        /// Decides tool calls that the backend could not handle automatically.
        /// When null, those remaining calls are denied.
        /// </summary>
        public IToolPolicy? ToolPolicy { get; init; }

        public IAgentObserver? Observer { get; init; }

        /// <summary>
        /// Called for every MessageChunkAppended backend event after Observer.
        /// </summary>
        public AgentChunkHandler? OnChunk { get; init; }

        /// <summary>
        /// Called for every Custom backend event after Observer.
        /// </summary>
        public AgentCustomEventHandler? OnCustomEvent { get; init; }
    }
}
