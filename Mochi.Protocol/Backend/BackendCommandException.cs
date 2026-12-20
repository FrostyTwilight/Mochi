namespace Mochi.Protocol.Backend
{
    public sealed class BackendCommandException(BackendError error)
        : Exception(error.Message)
    {
        public BackendError Error { get; } = error;
    }
}
