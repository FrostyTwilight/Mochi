using Mochi.Protocol.Events;

namespace Mochi.Backend.Services
{
    internal sealed class GlobalEventService(BackendOutputService _output)
    {
        public void Publish(GlobalEvent ev)
        {
            _output.WriteEvent(ev);
        }
    }
}
