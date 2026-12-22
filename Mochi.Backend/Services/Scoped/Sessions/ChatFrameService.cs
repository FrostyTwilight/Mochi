using DeepSeek;
using DeepSeek.Chat;
using Microsoft.Extensions.Options;
using Mochi.Backend.Services;
using Mochi.Backend.Services.Tools;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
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
        private readonly GlobalEventService _events;
        private readonly ConversationActivityService _activity;
        private readonly Lock _gate = new();
        private Frame? _frame;


        public ChatFrameService(
            IOptions<BackendConfig> options,
            ApiKeyCredential credential,
            SessionMetadataService metadata,
            ChatHistoryService history,
            ChatFrameReceiver receiver,
            ToolRegistry tools,
            GlobalEventService events,
            ConversationActivityService activity)
        {
            var client = new DeepSeekClient(
                credential,
                new DeepSeekClientOptions()
                {
                    Endpoint = new(options.Value.DeepSeekEndpointBaseURL),
                });

            _chat = client.GetChatClient(options.Value.DeepSeekModel);
            _metadata = metadata;
            _history = history;
            _receiver = receiver;
            _tools = tools;
            _events = events;
            _activity = activity;
        }

        public ChatFrameStatus GetStatus()
        {
            lock (_gate)
            {
                return new ChatFrameStatus
                {
                    IsRunning = _frame is { Ended: false }
                };
            }
        }

        public async Task StopFrameAsync()
        {
            Frame? frame;
            lock (_gate)
            {
                frame = _frame;
                _frame = null;
            }
            if (frame is null)
            {
                return;
            }
            if (!frame.Ended)
            {
                frame.StopSource.Cancel();
            }
            try
            {
                try
                {
                    await frame.Task;
                }
                catch (OperationCanceledException)
                    when (frame.StopSource.IsCancellationRequested)
                {
                }
            }
            finally
            {
                frame.StopSource.Dispose();
            }
        }

        public async Task QueueRunFrameAsync(ChatReasoningEffort thinking,
            CancellationToken cancellationToken)
        {
            EnsureCanRunFrame();
            Frame? previous;
            lock (_gate)
            {
                previous = _frame;
                if (previous is { Ended: false })
                {
                    throw new InvalidOperationException(
                        "The previous chat frame has not finished yet.");
                }
            }
            if (previous is not null)
            {
                lock (_gate)
                {
                    _frame = null;
                }
                try
                {
                    await previous.Task;
                }
                finally
                {
                    previous.StopSource.Dispose();
                }
            }

            await _metadata.EnsureValidAsync(cancellationToken);

            var chatMessages = await _history.SyncAsync();
            if (chatMessages is null)
            {
                throw new InvalidOperationException(
                    "Toolcall and ToolcallResult messages must be paired before running a frame.");
            }

            var stopSource =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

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
                CancellationToken = stopSource.Token
            });

            var stopToken = stopSource.Token;
            var frame = new Frame(stopSource);
            lock (_gate)
            {
                _frame = frame;
            }
            frame.Task = Task.Run(async () =>
            {
                GlobalEvent ev;
                try
                {
                    ev = await _receiver.RunAsync(
                        stream, titleRequested, stopToken);
                }
                finally
                {
                    frame.Ended = true;
                }
                _events.Publish(ev);
            });
        }

        public void EnsureCanRunFrame()
        {
            if (_activity.IsCompacting)
            {
                throw new InvalidOperationException(
                    "The conversation is being compacted.");
            }
            lock (_gate)
            {
                if (_frame is { Ended: false })
                {
                    throw new InvalidOperationException(
                        "The previous chat frame has not finished yet.");
                }
            }
        }

        async ValueTask IAsyncDisposable.DisposeAsync()
        {
            await StopFrameAsync();
        }

        private sealed class Frame(CancellationTokenSource stopSource)
        {
            public CancellationTokenSource StopSource { get; } = stopSource;
            public volatile bool Ended;
            public Task Task { get; set; } = null!;
        }
    }
}
