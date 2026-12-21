namespace Mochi.Protocol.Backend
{
    public sealed class BackendError
    {
        public string Type { get; init; } = "";
        public string Message { get; init; } = "";
        public string? StackTrace { get; init; }

        public static BackendError FromException(Exception exception)
        {
            return new()
            {
                Type = exception.GetType().FullName ?? exception.GetType().Name,
                Message = exception.Message,
                StackTrace = exception.StackTrace
            };
        }
    }
}
