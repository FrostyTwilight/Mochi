namespace Mochi.Client.Sessions
{
    public sealed class SessionRuntimeOptions
    {
        /// <summary>
        /// Used when a caller does not specify a backend profile.
        /// </summary>
        public BackendProfile? DefaultProfile { get; set; }
    }
}
