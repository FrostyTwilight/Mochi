namespace Mochi.Client.Sessions
{
    public sealed class SessionRuntimeOptions
    {
        /// <summary>
        /// Used when a caller does not specify a backend profile.
        /// </summary>
        public BackendProfile? DefaultProfile { get; set; }

        public TimeSpan BackendInactivityTimeout { get; set; } = TimeSpan.FromMinutes(30);
        public TimeSpan BackendCleanupInterval { get; set; } = TimeSpan.FromMinutes(1);
    }
}
