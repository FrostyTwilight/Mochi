using DeepSeek.Chat;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ChatHistoryService(SessionMessageManagerService _messages)
    {
        private List<ChatMessage> _chatMessages = [];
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

            var messages = (await _messages.GetMessagesAfterAsync(lastSyncId))
                            .OrderBy(x => x.Id)
                            .ToList();

            var lastCompactIndex = messages.FindLastIndex(x =>
                x.Kind == Message.MessageKind.Compact);
            if (lastCompactIndex >= 0)
            {
                messages = messages.Skip(lastCompactIndex).ToList();
            }

            if (!AreToolcallsPaired(messages))
            {
                return null;
            }

            var chatMessages = new List<ChatMessage>(_chatMessages);
            if (lastCompactIndex >= 0)
            {
                chatMessages.Clear();
            }

            List<ChatContentPart> parts = [];
            List<ToolCall> toolCalls = [];
            List<JsonElement> serverCalls = [];
            List<JsonElement> annotations = [];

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

                    for (; i < messages.Count; i++)
                    {
                        var v = messages[i];

                        if (v.Kind == Message.MessageKind.Toolcall)
                        {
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
                        else
                        {
                            throw new NotImplementedException();
                        }
                        parts.Add(part);
                    }

                    i--;

                    msg = messages[i];

                    chatMessages.Add(new()
                    {
                        Role = lastKind == Message.MessageKind.User ? "user" : "assistant",
                        Content = new(parts),
                        ToolCalls = toolCalls.Count > 0 ? [.. toolCalls] : null,
                        ServerToolCalls = serverCalls.Count > 0 ? [.. serverCalls] : null,
                        Annotations = annotations.Count > 0 ? [.. annotations] : null,
                    });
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
                    chatMessages.Add(new()
                    {
                        Role = "tool",
                        ToolCallId = msg.ToolCallId is null
                            ? null
                            : ToolcallIds.GetProviderId(msg.ToolCallId),
                        Content = msg.Content,
                    });
                }
                else if (msg.Kind == Message.MessageKind.Reminder)
                {
                    chatMessages.Add(new()
                    {
                        Role = "latest_reminder",
                        Content = msg.Content
                    });
                }
                else if (msg.Kind == Message.MessageKind.Compact)
                {
                    chatMessages.Clear();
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

                lastSyncId = msg.Id;
            }

            _chatMessages = chatMessages;
            _lastSyncId = lastSyncId;
            return _chatMessages;
        }

        private static bool AreToolcallsPaired(List<Message> messages)
        {
            HashSet<string> pendingToolcallIds = [];
            foreach (var message in messages)
            {
                if (message.Kind == Message.MessageKind.Toolcall)
                {
                    if (string.IsNullOrEmpty(message.ToolCallId) ||
                        !pendingToolcallIds.Add(message.ToolCallId))
                    {
                        return false;
                    }
                }
                else if (message.Kind == Message.MessageKind.ToolcallResult)
                {
                    if (string.IsNullOrEmpty(message.ToolCallId) ||
                        !pendingToolcallIds.Remove(message.ToolCallId))
                    {
                        return false;
                    }
                }
            }
            return pendingToolcallIds.Count == 0;
        }
    }
}
