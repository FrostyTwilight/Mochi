using Mochi.Backend.Services.Tools;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ToolcallService(
        SessionMessageManagerService _messages,
        ToolExecutor _executor,
        GlobalEventService _events) : IAsyncDisposable
    {
        public const string DeniedResult = "Tool call was denied by the frontend.";
        public const string CancelledResult =
            "Tool call was cancelled by the frontend.";
        public const string FailedResultPrefix = "Tool execution failed: ";

        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<string, Batch> _inFlight =
            new(StringComparer.Ordinal);
        private bool _disposed;

        public async Task<bool> HasRunningBatchesAsync()
        {
            await _gate.WaitAsync();
            try
            {
                return _inFlight.Count > 0;
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<string[]> QueueRunAsync(string[] toolCallIds,
            CancellationToken cancellationToken = default)
        {
            var batch = await StartBatchAsync(toolCallIds, cancellationToken);
            _ = batch.Task.ContinueWith(static task => _ = task.Exception,
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted |
                    TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return batch.RequestIds;
        }

        public async Task<Message[]> RunAsync(string[] toolCallIds,
            CancellationToken cancellationToken = default)
        {
            return await (await StartBatchAsync(toolCallIds, cancellationToken)).Task;
        }

        private async Task<Batch> StartBatchAsync(string[] toolCallIds,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var toolcalls = await GetUnresolvedToolcallsAsync(toolCallIds);
                var stopSource =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var requestIds = toolcalls
                    .Select(_ => Guid.NewGuid().ToString("N"))
                    .ToArray();
                var batch = new Batch(toolcalls, requestIds, stopSource);
                foreach (var toolcall in toolcalls)
                {
                    _inFlight.Add(toolcall.ToolCallId!, batch);
                }
                batch.Task = Task.Run(() => RunBatchAsync(batch, toolcalls));
                return batch;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<Message[]> RunBatchAsync(Batch batch,
            List<Message> toolcalls)
        {
            var cancellationToken = batch.StopSource.Token;
            var results = new List<Message>(toolcalls.Count);
            try
            {
                for (var index = 0; index < toolcalls.Count; index++)
                {
                    var toolcall = toolcalls[index];
                    cancellationToken.ThrowIfCancellationRequested();
                    string content;
                    try
                    {
                        content = await _executor.ExecuteAsync(
                            toolcall, cancellationToken);
                    }
                    catch (OperationCanceledException)
                        when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        content = FailedResultPrefix + ex.Message;
                    }
                    results.Add(await AppendResultAsync(
                        toolcall, content, batch.RequestIds[index]));
                }
                return results.ToArray();
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                for (var index = results.Count; index < toolcalls.Count; index++)
                {
                    _events.Publish(new GlobalEvent
                    {
                        Kind = GlobalEvent.EventKind.ToolcallRunFailed,
                        SessionId = _messages.SessionId,
                        RequestId = batch.RequestIds[index],
                        ToolCallIds = [toolcalls[index].ToolCallId!],
                        Error = BackendError.FromException(ex)
                    });
                }
                throw;
            }
            finally
            {
                await RemoveBatchAsync(batch);
            }
        }

        private async Task RemoveBatchAsync(Batch batch)
        {
            await _gate.WaitAsync(CancellationToken.None);
            try
            {
                foreach (var toolCallId in batch.ToolCallIds)
                {
                    if (_inFlight.TryGetValue(toolCallId, out var owner) &&
                        owner == batch)
                    {
                        _inFlight.Remove(toolCallId);
                    }
                }
            }
            finally
            {
                _gate.Release();
            }
            batch.StopSource.Dispose();
        }

        public async Task<Message[]> DenyAsync(string[] toolCallIds,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var toolcalls = await GetUnresolvedToolcallsAsync(toolCallIds);
                var results = new List<Message>(toolcalls.Count);
                foreach (var toolcall in toolcalls)
                {
                    results.Add(await AppendResultAsync(toolcall, DeniedResult));
                }
                return results.ToArray();
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<Message[]> CancelPendingAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Batch[] running;
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                running = _inFlight.Values.Distinct().ToArray();
                foreach (var batch in running)
                {
                    batch.StopSource.Cancel();
                }
            }
            finally
            {
                _gate.Release();
            }
            foreach (var batch in running)
            {
                await IgnoreFailureAsync(batch.Task);
            }

            var requestIds = running
                .SelectMany(batch => batch.ToolCallIds.Zip(batch.RequestIds))
                .ToDictionary(pair => pair.First, pair => pair.Second,
                    StringComparer.Ordinal);
            cancellationToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var toolcalls = await _messages.GetPendingToolcallsAsync();
                var results = new List<Message>(toolcalls.Count);
                foreach (var toolcall in toolcalls)
                {
                    if (_inFlight.ContainsKey(toolcall.ToolCallId!))
                    {
                        continue;
                    }
                    results.Add(await AppendResultAsync(
                        toolcall, CancelledResult,
                        requestIds.GetValueOrDefault(toolcall.ToolCallId!)));
                }
                return results.ToArray();
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<long> AddResultMessageAsync(string toolCallId, string content,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var toolcalls = await GetUnresolvedToolcallsAsync([toolCallId]);
                var result = await AppendResultAsync(toolcalls[0], content);
                return result.Id;
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<List<Message>> GetUnresolvedToolcallsAsync(string[] toolCallIds)
        {
            if (toolCallIds.Length == 0)
            {
                throw new ArgumentException(
                    "At least one toolcall ID is required.", nameof(toolCallIds));
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var toolCallId in toolCallIds)
            {
                if (!seen.Add(toolCallId))
                {
                    throw new InvalidOperationException(
                        $"Toolcall '{toolCallId}' was specified more than once.");
                }
            }

            var pending = await _messages.GetPendingToolcallsAsync(toolCallIds);
            var pendingById = pending.ToDictionary(
                toolcall => toolcall.ToolCallId!, StringComparer.Ordinal);
            var toolcalls = new List<Message>(toolCallIds.Length);
            foreach (var toolCallId in toolCallIds)
            {
                if (_inFlight.ContainsKey(toolCallId))
                {
                    throw new InvalidOperationException(
                        $"Toolcall '{toolCallId}' is already being executed.");
                }
                if (!pendingById.TryGetValue(toolCallId, out var toolcall))
                {
                    throw new InvalidOperationException(
                        $"Toolcall '{toolCallId}' is not an unresolved " +
                        "toolcall in the active history.");
                }
                toolcalls.Add(toolcall);
            }
            return toolcalls;
        }

        private async Task<Message> AppendResultAsync(Message toolcall, string content,
            string? requestId = null)
        {
            var result = new Message
            {
                Kind = Message.MessageKind.ToolcallResult,
                ToolCallId = toolcall.ToolCallId,
                Content = content
            };
            await _messages.AppendMessageAsync(result, requestId);
            return result;
        }

        private static async Task IgnoreFailureAsync(Task task)
        {
            try
            {
                await task;
            }
            catch (Exception)
            {
                // A batch reports its own failure. Cancellation is expected here.
            }
        }

        public async ValueTask DisposeAsync()
        {
            Batch[] running;
            await _gate.WaitAsync();
            try
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                running = _inFlight.Values.Distinct().ToArray();
                foreach (var batch in running)
                {
                    batch.StopSource.Cancel();
                }
            }
            finally
            {
                _gate.Release();
            }

            foreach (var batch in running)
            {
                await IgnoreFailureAsync(batch.Task);
            }
            _gate.Dispose();
        }

        private sealed class Batch(IReadOnlyList<Message> toolcalls,
            string[] requestIds, CancellationTokenSource stopSource)
        {
            public string[] ToolCallIds { get; } =
                [.. toolcalls.Select(toolcall => toolcall.ToolCallId!)];
            public string[] RequestIds { get; } = requestIds;
            public CancellationTokenSource StopSource { get; } = stopSource;
            public Task<Message[]> Task { get; set; } = null!;
        }
    }
}
