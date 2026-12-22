using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class SessionFileService(
        IOptions<BackendConfig> _config
        ) : IDisposable
    {
        public string SessionId { get; private set; } = "";
        private string _root = "";
        private SessionLock? _sessionLock;

        public void SetId(string normalizedId)
        {
            var root = Path.GetFullPath(Path.Combine(_config.Value.DataRoot, "sessions", normalizedId));
            Directory.CreateDirectory(root);

            var sessionLock = SessionLock.Acquire(root);
            SessionId = normalizedId;
            _root = root;
            _sessionLock = sessionLock;
        }
        public string GetFullPath(string name)
        {
            if (_root.Length == 0)
            {
                throw new InvalidOperationException(
                    "A session must be open before accessing session files.");
            }
            return Path.GetFullPath(Path.Combine(_root, name));
        }

        public void Dispose()
        {
            _sessionLock?.Dispose();
            _sessionLock = null;
        }
    }
}
