using Mochi.Backend.Services.Tools;
using Mochi.Protocol.Messages;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ToolcallService(
        SessionMessageManagerService _messages,
        ToolExecutor _executor)
    {
        public const string DeniedResult = "Tool call was denied by the frontend.";
        public const string CancelledResult =
            "Tool call was cancelled by the frontend.";
        public const string FailedResultPrefix = "Tool execution failed: ";

        public async Task<Message[]> RunAsync(string[] toolCallIds,
            CancellationToken cancellationToken = default)
        {
            var toolcalls = await GetUnresolvedToolcallsAsync(toolCallIds);
            var results = new List<Message>(toolcalls.Count);
            foreach (var toolcall in toolcalls)
            {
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
                results.Add(await AppendResultAsync(toolcall, content));
            }
            return results.ToArray();
        }

        public async Task<Message[]> DenyAsync(string[] toolCallIds,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toolcalls = await GetUnresolvedToolcallsAsync(toolCallIds);
            var results = new List<Message>(toolcalls.Count);
            foreach (var toolcall in toolcalls)
            {
                results.Add(await AppendResultAsync(toolcall, DeniedResult));
            }
            return results.ToArray();
        }

        public async Task<Message[]> CancelPendingAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toolcalls = await _messages.GetPendingToolcallsAsync();
            var results = new List<Message>(toolcalls.Count);
            foreach (var toolcall in toolcalls)
            {
                results.Add(await AppendResultAsync(toolcall, CancelledResult));
            }
            return results.ToArray();
        }

        public async Task<long> AddResultMessageAsync(string toolCallId, string content,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var toolcalls = await GetUnresolvedToolcallsAsync([toolCallId]);
            var result = await AppendResultAsync(toolcalls[0], content);
            return result.Id;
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

        private async Task<Message> AppendResultAsync(Message toolcall, string content)
        {
            var result = new Message
            {
                Kind = Message.MessageKind.ToolcallResult,
                ToolCallId = toolcall.ToolCallId,
                Content = content
            };
            await _messages.AppendMessageAsync(result);
            return result;
        }
    }
}
