using Mochi.Protocol.Events;
using System.Text.Json.Serialization;

namespace Mochi.Protocol.Backend
{
    public sealed class BackendEventMessage
    {
        [JsonPropertyName("type")]
        public string Type { get; init; } = BackendMessageTypes.Event;

        [JsonPropertyName("event")]
        public required GlobalEvent Event { get; init; }
    }
}
