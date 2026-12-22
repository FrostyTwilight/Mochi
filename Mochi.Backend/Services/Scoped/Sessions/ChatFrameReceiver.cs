using DeepSeek.Chat;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ChatFrameReceiver(
        SessionMessageManagerService _messages,
        SessionMetadataService _metadata,
        GlobalEventService _events)
    {
        public async Task RunAsync(IAsyncEnumerable<ChatCompletion> stream,
            bool titleRequested, CancellationToken stopToken)
        {
            var parentMessage = new Message()
            {
                Kind = Message.MessageKind.Assistant,
                ContentKind = Message.MessageContentKind.Text
            };
            string? streamFinishReason = null;
            MessageUsage? streamUsage = null;
            var messageAppended = false;
            List<long> frameMessageIds = [];

            async Task AppendFrameMessageAsync(Message message)
            {
                message.IsBroken = true;
                await _messages.AppendMessageAsync(message);
                frameMessageIds.Add(message.Id);
            }

            async Task ReceiveReplyAsync()
            {
                Dictionary<int, Message> toolcalls = [];

                stopToken.ThrowIfCancellationRequested();

                await AppendFrameMessageAsync(parentMessage);
                messageAppended = true;

                await foreach (var v in stream)
                {
                    stopToken.ThrowIfCancellationRequested();

                    if (v.Usage is { } usage)
                    {
                        streamUsage = ToMessageUsage(usage);
                    }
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
                            await AppendFrameMessageAsync(new()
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
                            await AppendFrameMessageAsync(new()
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
                                await AppendFrameMessageAsync(tcParent);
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
                if (InputLimitError.IsExceeded(ex))
                {
                    try
                    {
                        await _metadata.SetInvalidAsync(true, CancellationToken.None);
                    }
                    catch (Exception markException)
                    {
                        failure = new AggregateException(failure, markException);
                    }
                }
            }

            if (messageAppended && streamUsage is not null)
            {
                try
                {
                    await _messages.SetMessageUsageAsync(parentMessage.Id, streamUsage);
                }
                catch (Exception ex)
                {
                    failure = failure is null
                        ? ex
                        : new AggregateException(failure, ex);
                }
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

            if (failure is null)
            {
                try
                {
                    await _messages.SetMessagesBrokenAsync([.. frameMessageIds], false);
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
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
                    failure = failure is null ? ex : new AggregateException(failure, ex);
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
        }

        private static MessageUsage ToMessageUsage(TokenUsage usage)
        {
            return new MessageUsage
            {
                PromptTokens = usage.PromptTokens,
                CompletionTokens = usage.CompletionTokens,
                TotalTokens = usage.TotalTokens,
                PromptCacheHitTokens = usage.PromptCacheHitTokens,
                PromptCacheMissTokens = usage.PromptCacheMissTokens,
                PromptTokensDetails = ToTokenDetails(usage.PromptTokensDetails),
                CompletionTokensDetails =
                    ToTokenDetails(usage.CompletionTokensDetails),
                ServerToolUse = usage.ServerToolUse is null
                    ? null
                    : new Dictionary<string, long>(usage.ServerToolUse)
            };
        }

        private static MessageTokenDetails? ToTokenDetails(TokenDetails? details)
        {
            return details is null
                ? null
                : new MessageTokenDetails
                {
                    ReasoningTokens = details.ReasoningTokens,
                    CachedTokens = details.CachedTokens,
                    SafetyTokens = details.SafetyTokens,
                    ThinkingTokens = details.ThinkingTokens
                };
        }
    }
}
