using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Protocol.Messages
{
    public class MessageEvent
    {
        public enum EventKind
        {
            ApeendMessage,
            AppendMessageChunk,
            FlushMessageChunk,
            FrameFinished
        }
        public required EventKind Kind { get; set; }
        public MessageContentChunk? Chunk { get; set; }
        public Message? Message { get; set; }
        public long CreatedAt { get; set; } = DateTime.UtcNow.ToBinary();
    }
}
