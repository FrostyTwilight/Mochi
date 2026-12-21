using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;

namespace Mochi.Protocol.Messages
{
    public class Message
    {
        public enum MessageKind
        {
            None,
            User,
            System,
            Assistant,
            Toolcall,
            ServerToolCall,
            ToolcallResult,
            Reminder,
            Annotation,
            Compact
        }

        public enum MessageContentKind
        {
            Text,
            Image,
            File
        }

        [Key]
        public long Id { get; set; }
        public long Parent {  get; set; }
        public long CreateAt { get; set; } = DateTime.UtcNow.ToBinary();
        public long LastUpdatedAt {  get; set; }

        public MessageContentKind ContentKind { get; set; }
        public MessageKind Kind { get; set; }
        public string? FinishReason { get; set; }
        public string? Content { get; set; }
        public string? ReasoningContent { get; set; }

        public string? ToolCallType { get; set; }
        public string? ToolCallId { get; set; }
        public string? ToolCallFuncName { get; set; }
        public string? ToolCallFuncArgs { get; set; }
        
        public string? ExtraData { get; set; }

        public bool IsDeleted { get; set; }
        public bool IsBroken { get; set; }
    }
}
