using Microsoft.Extensions.Configuration;
using System.Text.Json.Serialization;

namespace Mochi.Protocol.Backend
{
    public sealed class FileSystemConfig
    {
        [ConfigurationKeyName("read")]
        [JsonPropertyName("read")]
        public FileSystemAccessConfig Read { get; set; } = new();

        [ConfigurationKeyName("write")]
        [JsonPropertyName("write")]
        public FileSystemAccessConfig Write { get; set; } = new();
    }

    public sealed class FileSystemAccessConfig
    {
        [ConfigurationKeyName("whitelist")]
        [JsonPropertyName("whitelist")]
        public List<string> Whitelist { get; set; } = [];

        [ConfigurationKeyName("blacklist")]
        [JsonPropertyName("blacklist")]
        public List<string> Blacklist { get; set; } = [];
    }
}
