namespace Mochi.Client.Sessions
{
    public sealed class SessionDriverManagerOptions
    {
        public TimeSpan InactivityTimeout { get; set; } = TimeSpan.FromMinutes(30);
        public TimeSpan CleanupInterval { get; set; } = TimeSpan.FromMinutes(1);
    }
}
