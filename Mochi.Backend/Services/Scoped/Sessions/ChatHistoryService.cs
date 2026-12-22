using DeepSeek.Chat;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ChatHistoryService(SessionMessageManagerService _messages)
    {
        private List<ChatMessage> _chatMessages = [];
        private Dictionary<string, ToolcallPosition> _unmatchedToolcalls = [];
        private bool _hasInvalidToolcallPairing;
        private long _lastSyncId = -1;

        public async Task<List<ChatMessage>?> SyncAsync()
        {
            await _messages.FlushMessageChunksAsync();

            var lastSyncId = _lastSyncId;
            if (lastSyncId == -1)
            {
                var lastCompactId = await _messages.GetLastCompactMessageIdAsync();
                if (lastCompactId is not null)
                {
                    lastSyncId = lastCompactId.Value - 1;
                }
            }

            var (messages, lastMessageId) =
                await _messages.GetChatMessagesAfterAsync(lastSyncId);

            var chatMessages = new List<ChatMessage>(_chatMessages);
            var unmatchedToolcalls =
                new Dictionary<string, ToolcallPosition>(_unmatchedToolcalls);
            var hasInvalidToolcallPairing = _hasInvalidToolcallPairing;

            List<ChatContentPart> parts = [];
            List<ToolCall> toolCalls = [];
            List<JsonElement> serverCalls = [];
            List<JsonElement> annotations = [];
            List<(string ToolCallId, int Ordinal)> blockToolcalls = [];

            for (int i = 0; i < messages.Count; i++)
            {
                var msg = messages[i];
                if (msg.Kind == Message.MessageKind.User || msg.Kind == Message.MessageKind.Assistant)
                {
                    var lastKind = msg.Kind;

                    parts.Clear();
                    toolCalls.Clear();
                    serverCalls.Clear();
                    annotations.Clear();
                    blockToolcalls.Clear();

                    for (; i < messages.Count; i++)
                    {
                        var v = messages[i];

                        if (v.Kind == Message.MessageKind.Toolcall)
                        {
                            if (string.IsNullOrEmpty(v.ToolCallId))
                            {
                                hasInvalidToolcallPairing = true;
                            }
                            var ordinal = toolCalls.Count;

                            var tc = new ToolCall()
                            {
                                Id = v.ToolCallId is null
                                    ? null
                                    : ToolcallIds.GetProviderId(v.ToolCallId),
                                Type = v.ToolCallType ?? "function"
                            };
                            if (v.ToolCallType == "function")
                            {
                                tc.Function = new()
                                {
                                    Name = v.ToolCallFuncName ?? "",
                                    Arguments = v.ToolCallFuncArgs ?? "{}"
                                };
                            }

                            toolCalls.Add(tc);
                            if (!string.IsNullOrEmpty(v.ToolCallId))
                            {
                                blockToolcalls.Add((v.ToolCallId, ordinal));
                            }
                            continue;
                        }
                        else if (v.Kind == Message.MessageKind.ServerToolCall)
                        {
                            serverCalls.Add(JsonElement.Parse(v.Content ?? "{}"));
                            continue;
                        }
                        else if (v.Kind == Message.MessageKind.Annotation)
                        {
                            annotations.Add(JsonElement.Parse(v.Content ?? "{}"));
                            continue;
                        }
                        else
                        {
                            if (v.Kind != lastKind)
                            {
                                break;
                            }
                        }

                        ChatContentPart part;

                        if (v.ContentKind == Message.MessageContentKind.Text)
                        {
                            part = new ChatTextContentPart(v.Content ?? "");
                        }
                        else if (v.ContentKind == Message.MessageContentKind.Image)
                        {
                            part = new ChatImageContentPart(v.Content ?? "");
                        }
                        else if (v.ContentKind == Message.MessageContentKind.File)
                        {
                            part = new ChatFileContentPart
                            {
                                FileData = v.Content,
                                Filename = v.ExtraData
                            };
                        }
                        else
                        {
                            throw new NotImplementedException();
                        }
                        parts.Add(part);
                    }

                    i--;

                    msg = messages[i];

                    var chatMessage = new ChatMessage
                    {
                        Role = lastKind == Message.MessageKind.User ? "user" : "assistant",
                        Content = new(parts),
                        ToolCalls = toolCalls.Count > 0 ? [.. toolCalls] : null,
                        ServerToolCalls = serverCalls.Count > 0 ? [.. serverCalls] : null,
                        Annotations = annotations.Count > 0 ? [.. annotations] : null,
                    };
                    chatMessages.Add(chatMessage);
                    foreach (var (toolcallId, ordinal) in blockToolcalls)
                    {
                        if (!unmatchedToolcalls.TryAdd(
                                toolcallId,
                                new ToolcallPosition(chatMessage, ordinal)))
                        {
                            hasInvalidToolcallPairing = true;
                        }
                    }
                }
                else if (msg.Kind == Message.MessageKind.System)
                {
                    chatMessages.Add(new()
                    {
                        Role = "system",
                        Content = new(msg.Content ?? "")
                    });
                }
                else if (msg.Kind == Message.MessageKind.ToolcallResult)
                {
                    var toolMessage = new ChatMessage
                    {
                        Role = "tool",
                        ToolCallId = msg.ToolCallId is null
                            ? null
                            : ToolcallIds.GetProviderId(msg.ToolCallId),
                        Content = msg.Content,
                    };
                    if (string.IsNullOrEmpty(msg.ToolCallId) ||
                        !unmatchedToolcalls.Remove(
                            msg.ToolCallId, out var toolcallPosition))
                    {
                        hasInvalidToolcallPairing = true;
                        chatMessages.Add(toolMessage);
                        continue;
                    }

                    var toolcallIndex = chatMessages.FindIndex(message =>
                        ReferenceEquals(message, toolcallPosition.Message));
                    if (toolcallIndex < 0)
                    {
                        hasInvalidToolcallPairing = true;
                        chatMessages.Add(toolMessage);
                        continue;
                    }

                    var insertIndex = toolcallIndex + 1;
                    while (insertIndex < chatMessages.Count &&
                           chatMessages[insertIndex].Role == "tool" &&
                           GetToolcallOrdinal(
                               toolcallPosition.Message,
                               chatMessages[insertIndex].ToolCallId) <=
                           toolcallPosition.Ordinal)
                    {
                        insertIndex++;
                    }
                    chatMessages.Insert(insertIndex, toolMessage);
                }
                else if (msg.Kind == Message.MessageKind.Compact)
                {
                    chatMessages.Clear();
                    unmatchedToolcalls.Clear();
                    hasInvalidToolcallPairing = false;
                    chatMessages.Add(new()
                    {
                        Role = "system",
                        Content = new(msg.Content ?? "")
                    });
                }
                else
                {
                    throw new NotImplementedException();
                }

            }

            lastSyncId = lastMessageId;

            _chatMessages = chatMessages;
            _unmatchedToolcalls = unmatchedToolcalls;
            _hasInvalidToolcallPairing = hasInvalidToolcallPairing;
            _lastSyncId = lastSyncId;
            if (hasInvalidToolcallPairing || unmatchedToolcalls.Count > 0)
            {
                return null;
            }
            return _chatMessages;
        }

        public void Reset()
        {
            _chatMessages = [];
            _unmatchedToolcalls = [];
            _hasInvalidToolcallPairing = false;
            _lastSyncId = -1;
        }

        private static int GetToolcallOrdinal(ChatMessage message,
            string? providerToolCallId)
        {
            var toolcalls = message.ToolCalls;
            if (toolcalls is null || providerToolCallId is null)
            {
                return int.MaxValue;
            }
            for (var index = 0; index < toolcalls.Count; index++)
            {
                if (toolcalls[index].Id == providerToolCallId)
                {
                    return index;
                }
            }
            return int.MaxValue;
        }

        private sealed record ToolcallPosition(ChatMessage Message, int Ordinal);
    }
}
