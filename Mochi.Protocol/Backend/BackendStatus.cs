namespace Mochi.Protocol.Backend
{
    public sealed class BackendStatus
    {
        public bool IsIdle { get; set; }
        public string SessionId { get; set; } = "";
    }
}
