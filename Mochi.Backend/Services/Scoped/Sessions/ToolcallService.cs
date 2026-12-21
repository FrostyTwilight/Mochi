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
            var contents = new List<string>(toolcalls.Count);
            foreach (var toolcall in toolcalls)
            {
                try
                {
                    contents.Add(await _executor.ExecuteAsync(
                        toolcall, cancellationToken));
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    contents.Add(FailedResultPrefix + ex.Message);
                }
            }
            cancellationToken.ThrowIfCancellationRequested();

            var results = new List<Message>(toolcalls.Count);
            for (var i = 0; i < toolcalls.Count; i++)
            {
                results.Add(await AppendResultAsync(toolcalls[i], contents[i]));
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

        private async Task<List<Message>> GetUnresolvedToolcallsAsync(string[] toolCallIds)
        {
            if (toolCallIds.Length == 0)
            {
                throw new ArgumentException(
                    "At least one toolcall ID is required.", nameof(toolCallIds));
            }

            var toolcalls = new List<Message>(toolCallIds.Length);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var toolCallId in toolCallIds)
            {
                if (!seen.Add(toolCallId))
                {
                    throw new InvalidOperationException(
                        $"Toolcall '{toolCallId}' was specified more than once.");
                }
                toolcalls.Add(await GetUnresolvedToolcallAsync(toolCallId));
            }
            return toolcalls;
        }

        private async Task<Message> GetUnresolvedToolcallAsync(string toolCallId)
        {
            var toolcall = await _messages.GetToolcallAsync(toolCallId)
                ?? throw new InvalidOperationException(
                    $"Toolcall '{toolCallId}' was not found.");
            if (await _messages.HasToolcallResultAsync(toolCallId, toolcall.Id))
            {
                throw new InvalidOperationException(
                    $"Toolcall '{toolCallId}' already has a result.");
            }
            return toolcall;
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
