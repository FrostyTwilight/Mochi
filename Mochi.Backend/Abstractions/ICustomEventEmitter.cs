namespace Mochi.Backend.Abstractions
{
    public interface ICustomEventEmitter
    {
        void Emit(string customType, string customId, string customPayload);
    }
}
