using Microsoft.Extensions.Configuration;
using System.Text.Json.Serialization;

namespace Mochi.Protocol.Backend
{
    /// <summary>
    /// The backend execution configuration used when the backend starts. Changes
    /// take effect only after the backend is restarted.
    /// </summary>
    public sealed class BackendConfig
    {
        [ConfigurationKeyName("data")]
        [JsonPropertyName("data")]
        public string DataRoot { get; set; } = "data";

        [ConfigurationKeyName("base_url")]
        [JsonPropertyName("base_url")]
        public string DeepSeekEndpointBaseURL { get; set; } = "https://api.deepseek.com";

        [ConfigurationKeyName("model")]
        [JsonPropertyName("model")]
        public string DeepSeekModel { get; set; } = "deepseek-flash";

        [ConfigurationKeyName("auto_flush_chunk_time")]
        [JsonPropertyName("auto_flush_chunk_time")]
        public double AutoFlushChunkTime { get; set; } = 1;

        [ConfigurationKeyName("tools")]
        [JsonPropertyName("tools")]
        public List<ToolConfig> Tools { get; set; } = [];

        [ConfigurationKeyName("filesystem")]
        [JsonPropertyName("filesystem")]
        public FileSystemConfig FileSystem { get; set; } = new();
    }
}
