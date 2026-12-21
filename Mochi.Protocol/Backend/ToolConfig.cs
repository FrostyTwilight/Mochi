using Microsoft.Extensions.Configuration;
using System.Text.Json.Serialization;

namespace Mochi.Protocol.Backend
{
    public sealed class ToolConfig
    {
        [ConfigurationKeyName("assembly")]
        [JsonPropertyName("assembly")]
        public string Assembly { get; set; } = "";

        [ConfigurationKeyName("sha")]
        [JsonPropertyName("sha")]
        public string Sha { get; set; } = "";

        [ConfigurationKeyName("fullname")]
        [JsonPropertyName("fullname")]
        public string FullName { get; set; } = "";

        [ConfigurationKeyName("state")]
        [JsonPropertyName("state")]
        public string State { get; set; } = "";
    }
}
