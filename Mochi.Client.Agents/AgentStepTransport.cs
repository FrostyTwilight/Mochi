using Mochi.Client.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;

namespace Mochi.Client.Agents
{
    internal sealed class AgentStepTransport(
        SessionDriver driver, AgentEventReporter events)
    {
        public async Task<AgentStepResult> SendStepAsync(string[] args,
            int step, CancellationToken cancellationToken)
        {
            events.Step = step;
            var requestId = await driver.SendAsync<string>(
                "StepAgent", args, cancellationToken);
            while (true)
            {
                var ev = await driver.Events.ReadAsync(cancellationToken);
                await events.BackendEventAsync(ev, cancellationToken);
                if (ev.Kind == GlobalEvent.EventKind.AgentStepFinished &&
                    ev.RequestId == requestId)
                {
                    return ev.StepResult ?? throw new InvalidOperationException(
                        "The backend reported a finished agent step without a result.");
                }
                if (ev.Kind == GlobalEvent.EventKind.AgentStepFailed &&
                    ev.RequestId == requestId)
                {
                    throw ev.Error is null
                        ? new InvalidOperationException(
                            "The backend reported an agent step failure without details.")
                        : new BackendCommandException(ev.Error);
                }
            }
        }

        public async Task DrainEventsAsync(CancellationToken cancellationToken)
        {
            while (driver.Events.TryRead(out var ev))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await events.BackendEventAsync(ev, cancellationToken);
            }
        }

        public async Task<AgentToolResult> RunToolcallAsync(
            AgentToolCall call, CancellationToken cancellationToken)
        {
            var requestId = (await driver.SendAsync<string[]>(
                "RunToolcall", [call.Id], cancellationToken)).Single();
            while (true)
            {
                var ev = await driver.Events.ReadAsync(cancellationToken);
                await events.BackendEventAsync(ev, cancellationToken);
                if (ev.Kind == GlobalEvent.EventKind.MessageAppended &&
                    ev.RequestId == requestId &&
                    ev.Message is { Kind: Message.MessageKind.ToolcallResult } message)
                {
                    return ToToolResult(message);
                }
                if (ev.Kind == GlobalEvent.EventKind.ToolcallRunFailed &&
                    ev.RequestId == requestId)
                {
                    throw ev.Error is null
                        ? new InvalidOperationException(
                            "The backend reported a tool call failure without details.")
                        : new BackendCommandException(ev.Error);
                }
            }
        }

        public async Task<AgentToolResult> DenyToolcallAsync(
            string toolCallId, CancellationToken cancellationToken)
        {
            var results = await driver.SendAsync<Message[]>(
                "DenyToolcall", [toolCallId], cancellationToken);
            return ToToolResult(results.Single());
        }

        public async Task<AgentToolResult> AddToolcallResultMessageAsync(
            string toolCallId, string content, CancellationToken cancellationToken)
        {
            var resultId = await driver.SendAsync<long>(
                "AddToolcallResultMessage",
                [toolCallId, content], cancellationToken);
            return new AgentToolResult(toolCallId, content, resultId);
        }

        private static AgentToolResult ToToolResult(Message message)
        {
            return new AgentToolResult(
                message.ToolCallId ?? "",
                message.Content ?? "",
                message.Id);
        }
    }
}
