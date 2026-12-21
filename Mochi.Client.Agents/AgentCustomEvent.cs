namespace Mochi.Client.Agents
{
    public sealed record AgentCustomEvent(
        Guid RunId,
        string SessionId,
        int Step,
        string CustomType,
        string CustomId,
        string CustomPayload);

    public delegate ValueTask AgentCustomEventHandler(
        AgentCustomEvent customEvent, CancellationToken cancellationToken);
}
