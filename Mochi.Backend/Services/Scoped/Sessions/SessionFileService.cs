using Microsoft.Extensions.Options;
using Mochi.Protocol.Backend;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class SessionFileService(
        IOptions<BackendConfig> _config
        ) : IDisposable
    {
        public string SessionId { get; private set; } = "";
        private string _root = "";
        private readonly List<WeakReference<Stream>> _streams = [];
        private SessionLock? _sessionLock;

        public void SetId(string id)
        {
            var normalizedId = Guid.Parse(id).ToString("N");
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

        public Stream OpenStream(string name, FileMode mode, FileAccess access = FileAccess.ReadWrite, 
            FileShare share = FileShare.Read)
        {
            var path = GetFullPath(name);
            var stream = File.Open(path, mode, access, share);
            _streams.Add(new(stream));
            return stream;
        }

        public void Dispose()
        {
            try
            {
                foreach (var v in _streams)
                {
                    if(v.TryGetTarget(out var stream))
                    {
                        stream.Dispose();
                    }
                }
                _streams.Clear();
            }
            finally
            {
                // Release the session lock last so no session file is still open when
                // another backend is allowed to acquire the session.
                _sessionLock?.Dispose();
                _sessionLock = null;
            }
        }
    }
}
