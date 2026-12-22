using DeepSeek.Chat;
using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record StepAgentArgs(
        string Prompt = "",
        ChatReasoningEffort Thinking = ChatReasoningEffort.Low,
        int MaxSteps = 32);

    [Command("StepAgent", Hot = true)]
    [Command("RunAgentStep", Hot = true)]
    internal class StepAgentCommand(
        AgentLoopService _agent
        ) : CommandBase<StepAgentArgs>
    {
        public override Task<object?> Execute(StepAgentArgs args, TextWriter err,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_agent.QueueStep(
                args.Prompt, args.Thinking, args.MaxSteps, cancellationToken));
        }
    }
}
