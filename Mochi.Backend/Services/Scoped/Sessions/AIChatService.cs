using DeepSeek;
using DeepSeek.Chat;
using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System;
using System.ClientModel;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class AIChatService : IAsyncDisposable
    {
        private readonly DeepSeekClient _client;
        private readonly ChatClient _chat;
        private readonly SessionMessageManagerService _messages;
        private readonly SessionMetadataService _metadata;
        private readonly GlobalEventService _events;
        private readonly List<ChatMessage> _chatMessages = [];

        private Task? _curTask;
        private CancellationTokenSource? chatStopSource = new();

        private long lastSyncId = -1;
        private bool _hasStartedCompletion;

        public AIChatService(
            IOptions<MochiConfig> options,
            ApiKeyCredential credential,
            SessionMessageManagerService messages,
            SessionMetadataService metadata,
            GlobalEventService events)
        {
            _client = new(
                credential,
                new DeepSeekClientOptions()
                {
                    Endpoint = new(options.Value.OpenAIEndpointBaseURL),

                });

            _chat = _client.GetChatClient(options.Value.OpenAIModel);

            _messages = messages;
            _metadata = metadata;
            _events = events;
        }

        private async Task SyncMessagesAsync()
        {
            await _messages.FlushMessageChunksAsync();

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

            List<ChatContentPart> parts = [];
            List<ToolCall> toolCalls = [];
            List<JsonElement> serverCalls = [];
            List<JsonElement> annotations = [];

            for (int i = 0; i < messages.Count; i++)
            {
                var msg = messages[i];
                if (msg.Kind == Message.MessageKind.User || msg.Kind == Message.MessageKind.Assistant)
                {
                    if (msg.Kind == Message.MessageKind.Assistant)
                    {
                        _hasStartedCompletion = true;
                    }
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
                                Id = v.ToolCallId,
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
                        ToolCallId = msg.ToolCallId,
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

                lastSyncId = msg.Id;
            }

        }

        public async Task StopFrameAsync()
        {
            var stopSource = chatStopSource;
            var task = _curTask;
            chatStopSource = null;
            _curTask = null;
            stopSource?.Cancel();
            try
            {
                if (task is not null)
                {
                    try
                    {
                        await task;
                    }
                    catch (OperationCanceledException)
                        when (stopSource?.IsCancellationRequested == true)
                    {
                    }
                }
            }
            finally
            {
                stopSource?.Dispose();
            }
        }

        public async Task RunFrameAsync(CancellationToken cancellationToken)
        {
            await StopFrameAsync();

            await SyncMessagesAsync();

            chatStopSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            var metadata = await _metadata.GetAsync(cancellationToken);
            var titleRequested = !_hasStartedCompletion &&
                string.IsNullOrWhiteSpace(metadata.SummaryName);
            if (titleRequested)
            {
                _hasStartedCompletion = true;
            }
            var e = _chat.CompleteChatStreaming(new()
            {
                Messages = _chatMessages,
                // DeepSeek returns the conversation title alongside the first answer.
                // Once a title is stored, later requests do not ask for another one.
                Title = titleRequested ? new() { Enabled = true } : null,
            },
            new()
            {
                CancellationToken = chatStopSource.Token
            });

            var stopToken = chatStopSource.Token;
            var parentMessage = new Message()
            {
                Kind = Message.MessageKind.Assistant,
                ContentKind = Message.MessageContentKind.Text
            };
            string? streamFinishReason = null;
            var messageAppended = false;

            async Task ReceiveReplyAsync()
            {
                Dictionary<int, Message> toolcalls = [];

                stopToken.ThrowIfCancellationRequested();

                await _messages.AppendMessageAsync(parentMessage);
                messageAppended = true;

                await foreach (var v in e)
                {
                    stopToken.ThrowIfCancellationRequested();

                    if (v.Choices.Count == 0)
                    {
                        continue;
                    }
                    var choice = v.Choices[0];
                    if (!string.IsNullOrEmpty(choice.FinishReason))
                    {
                        streamFinishReason = choice.FinishReason;
                    }
                    if (choice.Delta is not { } delta)
                    {
                        continue;
                    }

                    if (titleRequested && !string.IsNullOrWhiteSpace(delta.Title))
                    {
                        stopToken.ThrowIfCancellationRequested();
                        var title = delta.Title.Trim();
                        await _metadata.SetSummaryIfEmptyAsync(title, stopToken);
                    }

                    if (!string.IsNullOrEmpty(delta.Content?.Text) || !string.IsNullOrEmpty(delta.ReasoningContent))
                    {
                        stopToken.ThrowIfCancellationRequested();
                        await _messages.AppendMessageChunkAsync(new()
                        {
                            Parent = parentMessage.Id,
                            ChunkContent = delta.Content?.Text,
                            ChunkReasoningContent = delta.ReasoningContent,
                        });
                    }


                    if (delta.ServerToolCalls is not null)
                    {
                        foreach (var call in delta.ServerToolCalls)
                        {
                            stopToken.ThrowIfCancellationRequested();
                            await _messages.AppendMessageAsync(new()
                            {
                                Kind = Message.MessageKind.ServerToolCall,
                                Content = call.ToString()
                            });
                        }
                    }
                    if (delta.Annotations is not null)
                    {
                        foreach (var ann in delta.Annotations)
                        {
                            stopToken.ThrowIfCancellationRequested();
                            await _messages.AppendMessageAsync(new()
                            {
                                Kind = Message.MessageKind.Annotation,
                                Content = ann.ToString()
                            });
                        }
                    }

                    if (delta.ToolCalls is not null)
                    {
                        foreach (var call in delta.ToolCalls)
                        {
                            if (!toolcalls.TryGetValue(call.Index ?? 0, out var tcParent))
                            {
                                tcParent = new()
                                {
                                    Kind = Message.MessageKind.Toolcall,
                                    ToolCallType = call.Type,
                                    ToolCallId = call.Id,
                                    ToolCallFuncName = call.Function?.Name
                                };
                                toolcalls.Add(call.Index ?? 0, tcParent);
                                stopToken.ThrowIfCancellationRequested();
                                await _messages.AppendMessageAsync(tcParent);
                            }
                            if (!string.IsNullOrEmpty(call.Function?.Arguments))
                            {
                                stopToken.ThrowIfCancellationRequested();
                                await _messages.AppendMessageChunkAsync(new()
                                {
                                    Parent = tcParent.Id,
                                    ToolCallFunctionArgs = call.Function?.Arguments
                                });
                            }
                        }
                    }
                }
                stopToken.ThrowIfCancellationRequested();
            }

            _curTask = Task.Run(async () =>
            {
                Exception? failure = null;
                var cancelled = false;
                try
                {
                    await ReceiveReplyAsync();
                }
                catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
                {
                    cancelled = true;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                string? finishReason = null;
                if (messageAppended)
                {
                    finishReason = failure is not null
                        ? MessageFinishReasons.Failed
                        : cancelled
                            ? MessageFinishReasons.Cancelled
                            : streamFinishReason ?? MessageFinishReasons.Incomplete;
                    try
                    {
                        await _messages.SetMessageFinishReasonAsync(
                            parentMessage.Id, finishReason);
                    }
                    catch (Exception ex)
                    {
                        failure = failure is null
                            ? ex
                            : new AggregateException(failure, ex);
                    }
                }

                try
                {
                    await _messages.FlushMessageChunksAsync();
                }
                catch (Exception ex)
                {
                    failure = failure is null ? ex : new AggregateException(failure, ex);
                }

                if (messageAppended && failure is not null &&
                    finishReason != MessageFinishReasons.Failed)
                {
                    try
                    {
                        await _messages.SetMessageFinishReasonAsync(
                            parentMessage.Id, MessageFinishReasons.Failed);
                    }
                    catch (Exception ex)
                    {
                        failure = failure is null
                            ? ex
                            : new AggregateException(failure, ex);
                    }
                }

                _events.Publish(new()
                {
                    Kind = failure is null
                        ? GlobalEvent.EventKind.ChatFrameFinished
                        : GlobalEvent.EventKind.ChatFrameFailed,
                    SessionId = _messages.SessionId,
                    Error = failure is null ? null : BackendError.FromException(failure)
                });
            }, cancellationToken);

        }

        async ValueTask IAsyncDisposable.DisposeAsync()
        {
            await StopFrameAsync();
        }
    }
}
