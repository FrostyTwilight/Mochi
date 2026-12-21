using Mochi.Backend.Abstractions;

namespace Mochi.Backend.Tests;

internal sealed class TestCustomEventEmitter : ICustomEventEmitter
{
    public List<(string CustomType, string CustomId, string CustomPayload)>
        Events { get; } = [];

    public void Emit(string customType, string customId, string customPayload)
    {
        Events.Add((customType, customId, customPayload));
    }
}
