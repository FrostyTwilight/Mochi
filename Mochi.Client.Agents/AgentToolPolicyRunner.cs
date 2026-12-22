using Mochi.Protocol.Messages;

namespace Mochi.Client.Agents
{
    internal static class AgentToolPolicyRunner
    {
        public static async Task ProcessPendingAsync(
            AgentStepTransport transport, AgentEventReporter events,
            AgentRunRequest request, Message[] pending, Guid runId,
            string sessionId, int step, CancellationToken cancellationToken)
        {
            foreach (var message in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var call = ToToolCall(message);
                ToolDecision decision;
                if (request.ToolPolicy is null)
                {
                    decision = ToolDecision.Deny;
                }
                else
                {
                    decision = await request.ToolPolicy.DecideAsync(
                        call,
                        new AgentToolCallContext(runId, sessionId, step),
                        cancellationToken)
                        ?? throw new InvalidOperationException(
                            "The tool policy returned no decision.");
                }
                await events.ToolDecidedAsync(call, decision);
                cancellationToken.ThrowIfCancellationRequested();

                AgentToolResult result = decision.Kind switch
                {
                    ToolDecisionKind.Run => await transport.RunToolcallAsync(
                        call, cancellationToken),
                    ToolDecisionKind.Deny => await transport.DenyToolcallAsync(
                        call.Id, cancellationToken),
                    ToolDecisionKind.ExternalResult =>
                        await transport.AddToolcallResultMessageAsync(
                            call.Id,
                            decision.Content
                                ?? throw new InvalidOperationException(
                                    "An external tool result requires content."),
                            cancellationToken),
                    _ => throw new InvalidOperationException(
                        $"Unsupported tool decision '{decision.Kind}'.")
                };
                await transport.DrainEventsAsync(cancellationToken);
                await events.ToolCompletedAsync(call, result);
            }
        }

        private static AgentToolCall ToToolCall(Message message)
        {
            return new AgentToolCall(
                message.ToolCallId ?? "",
                message.ToolCallFuncName ?? "",
                message.ToolCallFuncArgs ?? "");
        }
    }
}
