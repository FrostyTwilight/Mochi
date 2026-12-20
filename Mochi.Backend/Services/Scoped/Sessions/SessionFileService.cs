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
        public void SetId(string id)
        {
            SessionId = id;
            _root = Path.Combine(_config.Value.DataRoot, "sessions", id);

            if(!Directory.Exists(_root))
            {
                Directory.CreateDirectory(_root);
            }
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
            foreach (var v in _streams)
            {
                if(v.TryGetTarget(out var stream))
                {
                    stream.Dispose();
                }
            }
            _streams.Clear();
        }
    }
}
