using DeepSeek;
using DeepSeek.Chat;
using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Messages;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class AgentCompactService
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

        public AgentCompactService(
            IOptions<BackendConfig> options,
            ApiKeyCredential credential,
            ChatHistoryService history,
            ChatFrameService frames,
            AgentLoopService agent,
            SessionMessageManagerService messages)
        {
            var client = new DeepSeekClient(
                credential,
                new DeepSeekClientOptions
                {
                    Endpoint = new(options.Value.OpenAIEndpointBaseURL)
                });
            _chat = client.GetChatClient(options.Value.OpenAIModel);
            _history = history;
            _frames = frames;
            _agent = agent;
            _messages = messages;
        }

        public async Task<long> CompactAsync(ChatReasoningEffort thinking,
            CancellationToken cancellationToken)
        {
            if (_agent.HasActiveRun || _frames.GetStatus().IsRunning)
            {
                throw new InvalidOperationException(
                    "The agent must be idle before the conversation can be compacted.");
            }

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
            var result = await _chat.CompleteChatAsync(new ChatCompletionRequest
            {
                Messages = requestMessages,
                ReasoningEffort = thinking
            }, new RequestOptions
            {
                CancellationToken = cancellationToken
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
            var compactContent = string.Join("\n\n", systemPrompts.Append(summary));
            var compact = new Message
            {
                Kind = Message.MessageKind.Compact,
                ContentKind = Message.MessageContentKind.Text,
                Content = compactContent
            };
            await _messages.AppendMessageAsync(compact);
            return compact.Id;
        }
    }
}
