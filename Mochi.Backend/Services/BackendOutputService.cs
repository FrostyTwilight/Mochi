using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.Text.Json;

namespace Mochi.Backend.Services
{
    internal sealed class BackendOutputService
    {
        private readonly object _gate = new();
        private TextWriter? _writer;
        private bool _humanReadable = true;
        private JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

        public void Attach(TextWriter writer)
        {
            lock (_gate)
            {
                _writer = writer;
            }
        }

        public void Detach()
        {
            lock (_gate)
            {
                _writer = null;
            }
        }

        public void SetHumanReadable(bool humanReadable)
        {
            lock (_gate)
            {
                _humanReadable = humanReadable;
                _jsonOptions = new(_jsonOptions)
                {
                    WriteIndented = humanReadable
                };
            }
        }

        public bool TryPushEvent(GlobalEvent ev)
        {
            lock (_gate)
            {
                if (!_humanReadable && _writer is not null)
                {
                    BackendProtocol.WriteEvent(_writer, ev, _jsonOptions);
                    return true;
                }
                return false;
            }
        }

        public void WriteResult(object? result)
        {
            lock (_gate)
            {
                BackendProtocol.WriteResult(GetWriter(), result, _jsonOptions);
            }
        }

        public void WriteError(Exception exception)
        {
            lock (_gate)
            {
                BackendProtocol.WriteError(GetWriter(), exception, _jsonOptions);
            }
        }

        private TextWriter GetWriter()
        {
            return _writer ?? throw new InvalidOperationException(
                "The backend output channel is not attached.");
        }
    }
}
