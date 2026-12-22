using DeepSeek;
using DeepSeek.Chat;
using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace Mochi.Backend.Services
{
    internal class TemporaryChatService : IAsyncDisposable
    {
        private readonly ChatClient _chat;
        private readonly GlobalEventService _events;
        private readonly Lock _gate = new();
        private readonly HashSet<Task> _tasks = [];
        private readonly CancellationTokenSource _stopSource = new();
        private bool _disposed;

        public TemporaryChatService(
            IOptions<BackendConfig> options,
            ApiKeyCredential credential,
            GlobalEventService events)
        {
            var client = new DeepSeekClient(
                credential,
                new DeepSeekClientOptions
                {
                    Endpoint = new(options.Value.DeepSeekEndpointBaseURL)
                });
            _chat = client.GetChatClient(options.Value.DeepSeekModel);
            _events = events;
        }

        public string Queue(string prompt, ChatReasoningEffort thinking,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var requestId = Guid.NewGuid().ToString("N");
                var task = Task.Run(() =>
                    RunAsync(requestId, prompt, thinking, cancellationToken));
                _tasks.Add(task);
                _ = task.ContinueWith(RemoveTask, CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                return requestId;
            }
        }

        private void RemoveTask(Task task)
        {
            lock (_gate)
            {
                _tasks.Remove(task);
            }
        }

        private async Task RunAsync(string requestId, string prompt,
            ChatReasoningEffort thinking,
            CancellationToken cancellationToken)
        {
            try
            {
                using var callSource = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, _stopSource.Token);
                var content = await CompleteAsync(prompt, thinking, callSource.Token);
                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.TemporaryChatFinished,
                    RequestId = requestId,
                    Result = content
                });
            }
            catch (OperationCanceledException) when (_stopSource.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                _events.Publish(new()
                {
                    Kind = GlobalEvent.EventKind.TemporaryChatFailed,
                    RequestId = requestId,
                    Error = BackendError.FromException(ex)
                });
            }
        }

        private async Task<string> CompleteAsync(string prompt,
            ChatReasoningEffort thinking,
            CancellationToken cancellationToken)
        {
            var result = await _chat.CompleteChatAsync(new ChatCompletionRequest
            {
                Messages = [new ChatMessage { Role = "user", Content = new(prompt) }],
                ReasoningEffort = thinking
            }, new RequestOptions
            {
                CancellationToken = cancellationToken
            });
            var completion = result.Value
                ?? throw new InvalidOperationException(
                    "The temporary chat completion returned no result.");
            var choice = completion.Choices?.FirstOrDefault()
                ?? throw new InvalidOperationException(
                    "The temporary chat completion returned no choices.");
            return choice.Message?.Content?.Text ?? "";
        }

        public async ValueTask DisposeAsync()
        {
            Task[] tasks;
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                tasks = [.. _tasks];
            }

            _stopSource.Cancel();
            await Task.WhenAll(tasks);
            _stopSource.Dispose();
        }
    }
}
