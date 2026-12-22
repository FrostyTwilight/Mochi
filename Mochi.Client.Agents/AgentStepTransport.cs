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
            using var pumpStop =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pump = PumpEventsAsync(pumpStop.Token);
            var send = driver.SendAsync<AgentStepResult>(
                "StepAgent", args, CancellationToken.None);
            try
            {
                var result = await send.WaitAsync(cancellationToken);
                pumpStop.Cancel();
                await pump;
                await DrainEventsAsync(cancellationToken);
                return result;
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                pumpStop.Cancel();
                try
                {
                    await driver.ForceStopBackendAsync(CancellationToken.None);
                }
                catch (Exception)
                {
                    // The run is already cancelled; preserve that outcome.
                }
                try
                {
                    await send;
                }
                catch (Exception)
                {
                }
                try
                {
                    await pump;
                }
                catch (Exception)
                {
                }
                throw;
            }
            catch
            {
                pumpStop.Cancel();
                try
                {
                    await pump;
                }
                catch (Exception)
                {
                    // Keep the exception that ended the step.
                }
                throw;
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

        private async Task PumpEventsAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    var ev = await driver.Events.ReadAsync(cancellationToken);
                    await events.BackendEventAsync(ev, cancellationToken);
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
            }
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
