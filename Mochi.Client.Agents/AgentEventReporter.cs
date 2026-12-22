using Mochi.Protocol.Agents;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;

namespace Mochi.Client.Agents
{
    internal sealed class AgentEventReporter(
        AgentRunRequest request, Guid runId, string sessionId)
    {
        public int Step { get; set; }

        public async Task RunStartedAsync()
        {
            await EmitAsync(new AgentEvent
            {
                Kind = AgentEventKind.RunStarted,
                RunId = runId,
                SessionId = sessionId
            });
        }

        public async Task StepStartedAsync(int step)
        {
            Step = step;
            await EmitAsync(new AgentEvent
            {
                Kind = AgentEventKind.StepStarted,
                RunId = runId,
                SessionId = sessionId,
                Step = step
            });
        }

        public async Task ToolDecidedAsync(AgentToolCall call,
            ToolDecision decision)
        {
            await EmitAsync(new AgentEvent
            {
                Kind = AgentEventKind.ToolCallDecided,
                RunId = runId,
                SessionId = sessionId,
                Step = Step,
                ToolCall = call,
                Decision = decision
            });
        }

        public async Task ToolCompletedAsync(AgentToolCall call,
            AgentToolResult result)
        {
            await EmitAsync(new AgentEvent
            {
                Kind = AgentEventKind.ToolCallCompleted,
                RunId = runId,
                SessionId = sessionId,
                Step = Step,
                ToolCall = call,
                ToolResult = result
            });
        }

        public async Task ToolActionsAsync(AgentToolAction[] actions)
        {
            foreach (var action in actions)
            {
                var call = new AgentToolCall(
                    action.ToolCallId, action.ToolName, action.ToolArguments);
                if (action.Kind == AgentToolActionKind.Cancelled)
                {
                    await EmitAsync(new AgentEvent
                    {
                        Kind = AgentEventKind.ToolCallCancelled,
                        RunId = runId,
                        SessionId = sessionId,
                        Step = Step,
                        ToolCall = call,
                        ToolResult = action.Result is null
                            ? null
                            : ToToolResult(action.Result)
                    });
                    continue;
                }

                await ToolDecidedAsync(call,
                    action.Kind == AgentToolActionKind.Run
                        ? ToolDecision.Run
                        : ToolDecision.Deny);
                if (action.Result is not null)
                {
                    await ToolCompletedAsync(call, ToToolResult(action.Result));
                }
            }
        }

        public async Task BackendEventAsync(GlobalEvent ev,
            CancellationToken cancellationToken)
        {
            await EmitAsync(new AgentEvent
            {
                Kind = AgentEventKind.BackendEvent,
                RunId = runId,
                SessionId = sessionId,
                Step = Step,
                BackendEvent = ev
            });

            if (ev.Kind == GlobalEvent.EventKind.MessageChunkAppended &&
                ev.Chunk is { } chunk && request.OnChunk is not null)
            {
                await request.OnChunk(new AgentChunk(
                    runId,
                    sessionId,
                    Step,
                    chunk.Id,
                    chunk.Parent,
                    chunk.ChunkContent,
                    chunk.ChunkReasoningContent,
                    chunk.ToolCallFunctionArgs,
                    chunk.LastUpdate), cancellationToken);
            }
            else if (ev.Kind == GlobalEvent.EventKind.Custom &&
                request.OnCustomEvent is not null)
            {
                await request.OnCustomEvent(new AgentCustomEvent(
                    runId,
                    sessionId,
                    Step,
                    ev.CustomType ?? "",
                    ev.CustomId ?? "",
                    ev.CustomPayload ?? ""), cancellationToken);
            }
        }

        public async Task CompleteAsync(AgentRunResult result)
        {
            var kind = result.Outcome switch
            {
                AgentRunOutcome.Completed => AgentEventKind.RunCompleted,
                AgentRunOutcome.MaxStepsReached => AgentEventKind.RunCompleted,
                AgentRunOutcome.Cancelled => AgentEventKind.RunCancelled,
                AgentRunOutcome.Failed => AgentEventKind.RunFailed,
                AgentRunOutcome.Paused => AgentEventKind.RunPaused,
                _ => throw new InvalidOperationException(
                    $"Unsupported run outcome '{result.Outcome}'.")
            };
            await EmitAsync(new AgentEvent
            {
                Kind = kind,
                RunId = runId,
                SessionId = sessionId,
                Step = result.Steps,
                Result = result
            });
        }

        private async Task EmitAsync(AgentEvent agentEvent)
        {
            if (request.Observer is not null)
            {
                await request.Observer.OnEventAsync(agentEvent);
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
