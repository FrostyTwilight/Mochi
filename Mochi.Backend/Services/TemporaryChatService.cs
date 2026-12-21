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
        private readonly object _gate = new();
        private readonly HashSet<Task> _tasks = [];
        private readonly CancellationTokenSource _stopSource = new();
        private bool _disposed;

        public TemporaryChatService(
            IOptions<MochiConfig> options,
            ApiKeyCredential credential,
            GlobalEventService events)
        {
            var client = new DeepSeekClient(
                credential,
                new DeepSeekClientOptions
                {
                    Endpoint = new(options.Value.OpenAIEndpointBaseURL)
                });
            _chat = client.GetChatClient(options.Value.OpenAIModel);
            _events = events;
        }

        public string Queue(string prompt, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var requestId = Guid.NewGuid().ToString("N");
                var task = Task.Run(() => RunAsync(requestId, prompt, cancellationToken));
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
            CancellationToken cancellationToken)
        {
            try
            {
                using var callSource = CancellationTokenSource.CreateLinkedTokenSource(
                    cancellationToken, _stopSource.Token);
                var content = await CompleteAsync(prompt, callSource.Token);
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
            CancellationToken cancellationToken)
        {
            var result = await _chat.CompleteChatAsync(new ChatCompletionRequest
            {
                Messages = [new ChatMessage { Role = "user", Content = new(prompt) }]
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
