using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace Mochi.Protocol.Messages
{
    public class MessageContentChunk
    {
        [Key]
        public long Id { get; set; }
        public long Parent { get; set; }
        public string? ChunkContent { get; set; }
        public string? ChunkReasoningContent { get; set; }
        public string? ToolCallFunctionArgs { get; set; }
        public long LastUpdate { get; set; }
    }
}
