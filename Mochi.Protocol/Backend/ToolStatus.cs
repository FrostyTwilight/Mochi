namespace Mochi.Protocol.Backend
{
    public sealed class ToolStatus
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public bool IsEnabled { get; set; }
        public string State { get; set; } = "";
    }
}
