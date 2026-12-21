using DeepSeek;
using DeepSeek.Chat;
using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using System.ClientModel;
using System.ClientModel.Primitives;

namespace Mochi.Backend.Services
{
    internal class TemporaryChatService
    {
        private readonly ChatClient _chat;

        public TemporaryChatService(
            IOptions<MochiConfig> options,
            ApiKeyCredential credential)
        {
            var client = new DeepSeekClient(
                credential,
                new DeepSeekClientOptions
                {
                    Endpoint = new(options.Value.OpenAIEndpointBaseURL)
                });
            _chat = client.GetChatClient(options.Value.OpenAIModel);
        }

        public async Task<string> CompleteAsync(string prompt,
            CancellationToken cancellationToken = default)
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
    }
}
