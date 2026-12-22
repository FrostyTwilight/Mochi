namespace Mochi.Backend.Services.Scoped.Sessions
{
    /// <summary>
    /// An exclusive, process-lifetime OS file lock for a session. The lock file is
    /// intentionally kept on disk after release: the open handle, not the file's
    /// existence, is what owns the lock, so a crashed backend cannot leave a stale lock.
    /// </summary>
    internal sealed class SessionLock : IDisposable
    {
        public const string FileName = ".session.lock";

        private FileStream? _stream;

        private SessionLock(FileStream stream)
        {
            _stream = stream;
        }

        public static SessionLock Acquire(string sessionDirectory)
        {
            var path = Path.GetFullPath(Path.Combine(sessionDirectory, FileName));
            // The OS enforces that no other process can open the lock. FileShare.Delete
            // lets the owner delete the locked session directory while still holding it.
            var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite,
                FileShare.Delete, bufferSize: 1, FileOptions.None);
            return new SessionLock(stream);
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _stream, null)?.Dispose();
        }
    }
}
