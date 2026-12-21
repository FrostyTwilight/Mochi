namespace Mochi.Protocol.Backend
{
    public sealed class ToolStatus
    {
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public bool IsEnabled { get; set; }
        public string State { get; set; } = "";
        public bool Read { get; set; }
        public bool Write { get; set; }
        public bool Danger { get; set; }
        public bool Shell { get; set; }
    }
}
