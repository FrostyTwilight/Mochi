using System.Text.Json.Serialization;

namespace Mochi.Protocol.Backend
{
    public sealed class BackendResponse<T>
    {
        [JsonPropertyName("type")]
        public string Type { get; init; } = BackendMessageTypes.Result;

        [JsonPropertyName("ok")]
        public int Ok { get; init; }

        [JsonPropertyName("result")]
        public T Result { get; init; } = default!;

        [JsonPropertyName("error")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public BackendError? Error { get; init; }
    }
}
