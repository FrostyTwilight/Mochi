namespace Mochi.Protocol.Backend
{
    public sealed class BackendError
    {
        public string Type { get; init; } = "";
        public string Message { get; init; } = "";
        public string? StackTrace { get; init; }
    }
}
