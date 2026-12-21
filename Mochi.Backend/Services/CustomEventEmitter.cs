using Mochi.Backend.Abstractions;
using Mochi.Protocol.Events;

namespace Mochi.Backend.Services
{
    internal sealed class CustomEventEmitter(
        GlobalEventService _events,
        string _sessionId) : ICustomEventEmitter
    {
        public void Emit(string customType, string customId, string customPayload)
        {
            _events.Publish(new GlobalEvent
            {
                Kind = GlobalEvent.EventKind.Custom,
                SessionId = _sessionId,
                CustomType = customType,
                CustomId = customId,
                CustomPayload = customPayload
            });
        }
    }
}
