using Microsoft.Extensions.Options;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal class SessionFileService(
        IOptions<MochiConfig> _config
        ) : IDisposable
    {
        public string SessionId { get; set; } = "";
        private string _root = "";
        private readonly List<WeakReference<Stream>> _streams = [];
        private SessionLock? _sessionLock;
        private bool _disposed;

        public void SetId(string id)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            var normalizedId = Guid.Parse(id).ToString("N");
            if (_sessionLock != null)
            {
                if (SessionId == normalizedId)
                {
                    return;
                }
                throw new InvalidOperationException(
                    "A session has already been loaded by this session scope.");
            }

            var root = Path.GetFullPath(Path.Combine(_config.Value.DataRoot, "sessions", normalizedId));

            if(!Directory.Exists(root))
            {
                Directory.CreateDirectory(root);
            }

            var sessionLock = SessionLock.Acquire(root);
            SessionId = normalizedId;
            _root = root;
            _sessionLock = sessionLock;
        }
        public string GetFullPath(string name)
        {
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

        void IDisposable.Dispose()
        {
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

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
