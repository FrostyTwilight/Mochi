using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Text;
using System.Text.Json.Serialization;

namespace Mochi.Backend
{
    internal class MochiConfig
    {
        [ConfigurationKeyName("data")]
        public string DataRoot { get; set; } = "data";
        [ConfigurationKeyName("base_url")]
        public string OpenAIEndpointBaseURL { get; set; } = "https://api.deepseek.com";
        [ConfigurationKeyName("api_key")]
        public string OpenAIKey { get; set; } = "sk-";
        [ConfigurationKeyName("model")]
        public string OpenAIModel { get; set; } = "deepseek-flash";
        [ConfigurationKeyName("thinking")]
        public string? ThinkingLevel { get; set; }
        [ConfigurationKeyName("auto_flush_chunk_time")]
        public double AutoFlushChunkTime { get; set; } = 1;
    }
}
