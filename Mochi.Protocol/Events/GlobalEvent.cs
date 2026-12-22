using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;
using Mochi.Protocol.Sessions;

namespace Mochi.Protocol.Events
{
    public sealed class GlobalEvent
    {
        public enum EventKind
        {
            SessionLoaded,
            SessionLoadFailed,
            MessageAppended,
            MessageChunkAppended,
            MessageChunkFlushed,
            ChatFrameFinished,
            ChatFrameFailed,
            TemporaryChatFinished,
            TemporaryChatFailed,
            Custom,
            ToolcallRunFailed,
            AgentStepFinished,
            AgentStepFailed,
            AgentCompactFailed,
            MessageUpdated,
            MetadataChanged
        }

        public required EventKind Kind { get; set; }
        public string SessionId { get; set; } = "";
        public MessageContentChunk? Chunk { get; set; }
        public Message? Message { get; set; }
        public string? RequestId { get; set; }
        public string? Result { get; set; }
        public BackendError? Error { get; set; }
        public SessionMetadata? Metadata { get; set; }
        public string? CustomType { get; set; }
        public string? CustomId { get; set; }
        public string? CustomPayload { get; set; }
        public string[]? ToolCallIds { get; set; }
        public AgentStepResult? StepResult { get; set; }
        public long CreatedAt { get; set; } = DateTime.UtcNow.ToBinary();
    }
}
