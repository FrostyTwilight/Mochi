using DeepSeek.Chat;
using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record CompactAgentArgs(
        ChatReasoningEffort Thinking = ChatReasoningEffort.Low);

    [Command("CompactAgent", Hot = true)]
    [Command("AgentCompact", Hot = true)]
    internal class CompactAgentCommand(
        AgentCompactService _compact
        ) : CommandBase<CompactAgentArgs>
    {
        public override async Task<object?> Execute(CompactAgentArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return await _compact.CompactAsync(args.Thinking, cancellationToken);
        }
    }
}
