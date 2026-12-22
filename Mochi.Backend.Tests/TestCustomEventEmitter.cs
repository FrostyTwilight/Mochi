using Mochi.Backend.Abstractions;

namespace Mochi.Backend.Tests;

internal sealed class TestCustomEventEmitter : ICustomEventEmitter
{
    private readonly Lock _gate = new();

    public List<(string CustomType, string CustomId, string CustomPayload)> Events { get; } = [];

    public void Emit(string customType, string customId, string customPayload)
    {
        lock (_gate)
        {
            Events.Add((customType, customId, customPayload));
        }
    }
}
