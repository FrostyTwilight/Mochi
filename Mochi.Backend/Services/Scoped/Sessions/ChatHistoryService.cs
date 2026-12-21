using DeepSeek.Chat;
using Mochi.Protocol.Messages;
using System.Text.Json;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ChatHistoryService(SessionMessageManagerService _messages)
    {
        private readonly List<ChatMessage> _chatMessages = [];
        private long _lastSyncId = -1;

        public async Task<List<ChatMessage>> SyncAsync()
        {
            await _messages.FlushMessageChunksAsync();

            if (_lastSyncId == -1)
            {
                var lastCompactId = await _messages.GetLastCompactMessageIdAsync();
                if (lastCompactId is not null)
                {
                    _lastSyncId = lastCompactId.Value - 1;
                }
            }

            var messages = (await _messages.GetMessagesAfterAsync(_lastSyncId))
                            .OrderBy(x => x.Id)
                            .ToList();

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

                    _chatMessages.Add(new()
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
                    _chatMessages.Add(new()
                    {
                        Role = "system",
                        Content = new(msg.Content ?? "")
                    });
                }
                else if (msg.Kind == Message.MessageKind.ToolcallResult)
                {
                    _chatMessages.Add(new()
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
                    _chatMessages.Add(new()
                    {
                        Role = "latest_reminder",
                        Content = msg.Content
                    });
                }
                else if (msg.Kind == Message.MessageKind.Compact)
                {
                    _chatMessages.Clear();
                    _chatMessages.Add(new()
                    {
                        Role = "system",
                        Content = new(msg.Content ?? "")
                    });
                }
                else
                {
                    throw new NotImplementedException();
                }

                _lastSyncId = msg.Id;
            }

            return _chatMessages;
        }
    }
}
