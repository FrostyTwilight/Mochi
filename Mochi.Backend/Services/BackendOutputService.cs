using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.Text.Json;

namespace Mochi.Backend.Services
{
    internal sealed class BackendOutputService
    {
        private static readonly JsonSerializerOptions JsonOptions = new();

        private readonly Lock _gate = new();
        private TextWriter? _writer;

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

        public void WriteEvent(GlobalEvent ev)
        {
            lock (_gate)
            {
                if (_writer is null)
                {
                    return;
                }
                BackendProtocol.WriteEvent(_writer, ev, JsonOptions);
            }
        }

        public void WriteResult(object? result)
        {
            lock (_gate)
            {
                BackendProtocol.WriteResult(GetWriter(), result, JsonOptions);
            }
        }

        public void WriteError(Exception exception)
        {
            lock (_gate)
            {
                BackendProtocol.WriteError(GetWriter(), exception, JsonOptions);
            }
        }

        private TextWriter GetWriter()
        {
            return _writer ?? throw new InvalidOperationException(
                "The backend output channel is not attached.");
        }
    }
}
