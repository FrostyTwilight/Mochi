namespace Mochi.Client.Agents
{
    public sealed record AgentChunk(
        Guid RunId,
        string SessionId,
        int Step,
        long Id,
        long ParentMessageId,
        string? Content,
        string? ReasoningContent,
        string? ToolCallArguments,
        long LastUpdate);

    public delegate ValueTask AgentChunkHandler(
        AgentChunk chunk, CancellationToken cancellationToken);
}
