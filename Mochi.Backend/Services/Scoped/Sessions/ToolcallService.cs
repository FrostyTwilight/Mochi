using Mochi.Protocol.Messages;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class ToolcallService(SessionMessageManagerService _messages)
    {
        public const string PlaceholderResult = "Toolcall execution is not implemented.";
        public const string DeniedResult = "Tool call was denied by the frontend.";

        public async Task<Message> RunAsync(string toolCallId,
            CancellationToken cancellationToken = default)
        {
            var toolcall = await GetToolcallAsync(toolCallId);
            await EnsureNotResolvedAsync(toolCallId);
            var content = await ExecuteAsync(toolcall, cancellationToken);
            return await AppendResultAsync(toolcall, content);
        }

        public async Task<Message> DenyAsync(string toolCallId,
            CancellationToken cancellationToken = default)
        {
            var toolcall = await GetToolcallAsync(toolCallId);
            await EnsureNotResolvedAsync(toolCallId);
            return await AppendResultAsync(toolcall, DeniedResult);
        }

        protected virtual Task<string> ExecuteAsync(Message toolcall,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(PlaceholderResult);
        }

        private async Task<Message> GetToolcallAsync(string toolCallId)
        {
            var messages = await _messages.GetMessagesAsync();
            return messages.SingleOrDefault(x =>
                    x.Kind == Message.MessageKind.Toolcall &&
                    x.ToolCallId == toolCallId)
                ?? throw new InvalidOperationException(
                    $"Toolcall '{toolCallId}' was not found.");
        }

        private async Task EnsureNotResolvedAsync(string toolCallId)
        {
            var messages = await _messages.GetMessagesAsync();
            if (messages.Any(x =>
                    x.Kind == Message.MessageKind.ToolcallResult &&
                    x.ToolCallId == toolCallId))
            {
                throw new InvalidOperationException(
                    $"Toolcall '{toolCallId}' already has a result.");
            }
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
