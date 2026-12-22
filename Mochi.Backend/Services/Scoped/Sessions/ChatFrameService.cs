using DeepSeek;
using DeepSeek.Chat;
using Microsoft.Extensions.Options;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Tools;
using Mochi.Protocol.Backend;
using System.ClientModel;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ChatFrameService : IAsyncDisposable
    {
        private readonly ChatClient _chat;
        private readonly SessionMetadataService _metadata;
        private readonly ChatHistoryService _history;
        private readonly ChatFrameReceiver _receiver;
        private readonly ToolRegistry _tools;

        private Task? _curTask;
        private CancellationTokenSource? _chatStopSource = new();


        public ChatFrameService(
            IOptions<BackendConfig> options,
            ApiKeyCredential credential,
            SessionMetadataService metadata,
            ChatHistoryService history,
            ChatFrameReceiver receiver,
            ToolRegistry tools)
        {
            var client = new DeepSeekClient(
                credential,
                new DeepSeekClientOptions()
                {
                    Endpoint = new(options.Value.OpenAIEndpointBaseURL),
                });

            _chat = client.GetChatClient(options.Value.OpenAIModel);
            _metadata = metadata;
            _history = history;
            _receiver = receiver;
            _tools = tools;
        }

        public async Task StopFrameAsync()
        {
            var stopSource = _chatStopSource;
            var task = _curTask;
            _chatStopSource = null;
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

        public async Task QueueRunFrameAsync(ChatReasoningEffort thinking,
            CancellationToken cancellationToken)
        {
            await StopFrameAsync();
            await _metadata.EnsureValidAsync(cancellationToken);

            var chatMessages = await _history.SyncAsync();
            if (chatMessages is null)
            {
                throw new InvalidOperationException(
                    "Toolcall and ToolcallResult messages must be paired before running a frame.");
            }

            _chatStopSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

            var metadata = await _metadata.GetAsync(cancellationToken);
            var titleRequested = string.IsNullOrWhiteSpace(metadata.SummaryName);
            var chatTools = _tools.CreateChatTools();
            var stream = _chat.CompleteChatStreaming(new()
            {
                Messages = chatMessages,
                ReasoningEffort = thinking,
                Tools = chatTools.Count == 0 ? null : chatTools,
                StreamOptions = new() { IncludeUsage = true },
                // DeepSeek returns the conversation title alongside the first answer.
                // Keep requesting it until a non-empty title is stored.
                Title = titleRequested ? new() { Enabled = true } : null,
            },
            new()
            {
                CancellationToken = _chatStopSource.Token
            });

            var stopToken = _chatStopSource.Token;
            _curTask = Task.Run(
                () => _receiver.RunAsync(stream, titleRequested, stopToken),
                cancellationToken);
        }

        async ValueTask IAsyncDisposable.DisposeAsync()
        {
            await StopFrameAsync();
        }
    }
}
