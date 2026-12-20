using Microsoft.Extensions.Configuration;
using System.Text.Json.Serialization;

namespace Mochi.Protocol.Backend
{
    /// <summary>
    /// The backend execution configuration used when the backend starts. Changes
    /// take effect only after the backend is restarted.
    /// </summary>
    public sealed class MochiConfig
    {
        [ConfigurationKeyName("data")]
        [JsonPropertyName("data")]
        public string DataRoot { get; set; } = "data";

        [ConfigurationKeyName("base_url")]
        [JsonPropertyName("base_url")]
        public string OpenAIEndpointBaseURL { get; set; } = "https://api.deepseek.com";

        [ConfigurationKeyName("api_key")]
        [JsonPropertyName("api_key")]
        public string OpenAIKey { get; set; } = "sk-";

        [ConfigurationKeyName("model")]
        [JsonPropertyName("model")]
        public string OpenAIModel { get; set; } = "deepseek-flash";

        [ConfigurationKeyName("thinking")]
        [JsonPropertyName("thinking")]
        public string? ThinkingLevel { get; set; }

        [ConfigurationKeyName("auto_flush_chunk_time")]
        [JsonPropertyName("auto_flush_chunk_time")]
        public double AutoFlushChunkTime { get; set; } = 1;
    }
}
