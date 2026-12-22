using DeepSeek;
using DeepSeek.Chat;
using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class AgentCompactService : IAsyncDisposable
    {
        private const string SummaryRequest = """
            Summarize the conversation above so the assistant can continue the work with a
            smaller context. Write a concise but complete summary in the conversation's
            language. Preserve the user's goals, requirements and preferences; important facts,
            decisions and constraints; relevant files, paths, code changes and commands; tool
            results; and unfinished tasks or open questions. Do not add new information, do not
            answer the user, do not continue the conversation, and output only the summary.
            """;

        private readonly ChatClient _chat;
        private readonly ChatHistoryService _history;
        private readonly ChatFrameService _frames;
        private readonly AgentLoopService _agent;
        private readonly SessionMessageManagerService _messages;
        private readonly GlobalEventService _events;
        private readonly ConversationActivityService _activity;
        private readonly Lock _gate = new();
        private readonly CancellationTokenSource _stopSource = new();
        private Task? _task;
        private bool _disposed;

        public AgentCompactService(
            IOptions<BackendConfig> options,
            ApiKeyCredential credential,
            ChatHistoryService history,
            ChatFrameService frames,
            AgentLoopService agent,
            SessionMessageManagerService messages,
            GlobalEventService events,
            ConversationActivityService activity)
        {
            var client = new DeepSeekClient(
                credential,
                new DeepSeekClientOptions
                {
                    Endpoint = new(options.Value.DeepSeekEndpointBaseURL)
                });
            _chat = client.GetChatClient(options.Value.DeepSeekModel);
            _history = history;
            _frames = frames;
            _agent = agent;
            _messages = messages;
            _events = events;
            _activity = activity;
        }

        public async Task<string> QueueAsync(ChatReasoningEffort thinking,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_agent.HasActiveRun || _frames.GetStatus().IsRunning ||
                _activity.IsCompacting)
            {
                throw new InvalidOperationException(
                    "The agent must be idle before the conversation can be compacted.");
            }
            _activity.BeginCompaction();
            try
            {
                var chatMessages = await _history.SyncAsync();
                if (chatMessages is null)
                {
                    throw new InvalidOperationException(
                        "Toolcall and ToolcallResult messages must be paired before compacting the conversation.");
                }
                if (chatMessages.Count == 0)
                {
                    throw new InvalidOperationException(
                        "The conversation has no messages to compact.");
                }

                List<ChatMessage> requestMessages =
                [
                    .. chatMessages,
                    new() { Role = "user", Content = new(SummaryRequest) }
                ];
                var requestId = Guid.NewGuid().ToString("N");
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    var stopSource = CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken, _stopSource.Token);
                    _task = Task.Run(() => RunAsync(
                        requestId, requestMessages, thinking, stopSource));
                }
                return requestId;
            }
            catch
            {
                _activity.EndCompaction();
                throw;
            }
        }

        private async Task RunAsync(string requestId,
            List<ChatMessage> requestMessages, ChatReasoningEffort thinking,
            CancellationTokenSource stopSource)
        {
            try
            {
                var result = await _chat.CompleteChatAsync(new ChatCompletionRequest
                {
                    Messages = requestMessages,
                    ReasoningEffort = thinking
                }, new RequestOptions
                {
                    CancellationToken = stopSource.Token
                });
                var completion = result.Value
                    ?? throw new InvalidOperationException(
                        "The compact completion returned no result.");
                var choice = completion.Choices?.FirstOrDefault()
                    ?? throw new InvalidOperationException(
                        "The compact completion returned no choices.");
                var summary = choice.Message?.Content?.Text?.Trim();
                if (string.IsNullOrEmpty(summary))
                {
                    throw new InvalidOperationException(
                        "The compact completion returned an empty summary.");
                }

                var systemPrompts = await _messages.GetSystemPromptTextsAsync();
                var compactContent =
                    string.Join("\n\n", systemPrompts.Append(summary));
                var compact = new Message
                {
                    Kind = Message.MessageKind.Compact,
                    ContentKind = Message.MessageContentKind.Text,
                    Content = compactContent
                };
                await _messages.AppendMessageAsync(compact, requestId);
            }
            catch (OperationCanceledException)
                when (stopSource.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                _events.Publish(new GlobalEvent
                {
                    Kind = GlobalEvent.EventKind.AgentCompactFailed,
                    SessionId = _messages.SessionId,
                    RequestId = requestId,
                    Error = BackendError.FromException(exception)
                });
            }
            finally
            {
                lock (_gate)
                {
                    _task = null;
                }
                _activity.EndCompaction();
                stopSource.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            Task? task;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                _stopSource.Cancel();
                task = _task;
            }
            if (task is not null)
            {
                await task;
            }
            _stopSource.Dispose();
        }
    }
}
