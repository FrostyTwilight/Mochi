namespace Mochi.Client.Agents
{
    public sealed record AgentToolCallContext(Guid RunId, string SessionId, int Step);
}
