using Mochi.Client.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Globalization;

namespace Mochi.Client.Agents
{
    internal sealed class AgentLoop(
        SessionDriver driver,
        AgentRunRequest request,
        Guid runId,
        bool isNewSession,
        bool ownsDriver)
    {
        private readonly HashSet<string> _allowedTools =
            new(request.Profile.AllowedTools, StringComparer.Ordinal);
        private int _step;

        public async Task<AgentRunResult> RunAsync(CancellationToken cancellationToken)
        {
            if (!driver.TryBeginRun())
            {
                throw new InvalidOperationException(
                    "The session driver already has an active run or is no longer active.");
            }

            var sessionId = driver.SessionId;
            try
            {
                await EmitAsync(NewEvent(AgentEventKind.RunStarted));
                await ConfigureToolsAsync(cancellationToken);
                await CancelPendingToolCallsAsync(sessionId, cancellationToken);
                if (isNewSession &&
                    !string.IsNullOrWhiteSpace(request.Profile.Instructions))
                {
                    await driver.SendAsync<long>(
                        "AddSystemText", [request.Profile.Instructions], cancellationToken);
                }
                await driver.SendAsync<long>(
                    "AddUserText", [request.Prompt], cancellationToken);

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _step++;
                    await EmitAsync(NewEvent(AgentEventKind.StepStarted));
                    var frame = await RunFrameAsync(sessionId, cancellationToken);
                    if (frame.Error is not null)
                    {
                        return await CompleteAsync(sessionId,
                            AgentRunOutcome.Failed, error: frame.Error);
                    }

                    var pending = await driver.SendAsync<Message[]>(
                        "GetPendingToolcalls", cancellationToken);
                    if (pending.Length == 0)
                    {
                        return await CompleteAsync(sessionId,
                            AgentRunOutcome.Completed, frame.Message);
                    }
                    if (_step >= request.Profile.MaxSteps)
                    {
                        await CancelToolCallsAsync(
                            pending, sessionId, cancellationToken);
                        return await CompleteAsync(sessionId,
                            AgentRunOutcome.MaxStepsReached, frame.Message);
                    }

                    await ProcessToolCallsAsync(
                        pending, sessionId, cancellationToken);
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                await driver.StopBackendAsync(CancellationToken.None);
                return await CompleteAsync(
                    sessionId, AgentRunOutcome.Cancelled);
            }
            catch (Exception exception)
            {
                return await CompleteAsync(
                    sessionId, AgentRunOutcome.Failed, error: exception);
            }
            finally
            {
                driver.EndRun();
                if (ownsDriver)
                {
                    await driver.DisposeAsync();
                }
            }
        }

        private async Task ConfigureToolsAsync(CancellationToken cancellationToken)
        {
            var tools = await driver.SendAsync<ToolStatus[]>(
                "GetTools", cancellationToken);
            var toDisable = tools
                .Where(tool => tool.IsEnabled && !_allowedTools.Contains(tool.Name))
                .Select(tool => tool.Name)
                .ToArray();
            var toEnable = _allowedTools
                .Where(name => tools.All(tool =>
                    tool.Name != name || !tool.IsEnabled))
                .ToArray();

            if (toDisable.Length != 0)
            {
                await driver.SendAsync<string[]>(
                    "DisableTool", toDisable, cancellationToken);
            }
            if (toEnable.Length != 0)
            {
                await driver.SendAsync<string[]>(
                    "EnableTool", toEnable, cancellationToken);
            }
        }

        private async Task CancelPendingToolCallsAsync(string sessionId,
            CancellationToken cancellationToken)
        {
            var pending = await driver.SendAsync<Message[]>(
                "GetPendingToolcalls", cancellationToken);
            if (pending.Length != 0)
            {
                await CancelToolCallsAsync(
                    pending, sessionId, cancellationToken);
            }
        }

        private async Task CancelToolCallsAsync(Message[] pending,
            string sessionId, CancellationToken cancellationToken)
        {
            var calls = pending
                .Where(message => message.ToolCallId is not null)
                .ToDictionary(message => message.ToolCallId!,
                    StringComparer.Ordinal);
            var results = await driver.SendAsync<Message[]>(
                "CancelToolcalls", cancellationToken);
            foreach (var result in results)
            {
                calls.TryGetValue(result.ToolCallId ?? "", out var call);
                await EmitAsync(new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallCancelled,
                    RunId = runId,
                    SessionId = sessionId,
                    Step = _step,
                    ToolCall = call is null ? null : ToToolCall(call),
                    ToolResult = ToToolResult(result)
                });
            }
        }

        private async Task<FrameResult> RunFrameAsync(string sessionId,
            CancellationToken cancellationToken)
        {
            await driver.SendAsync<object?>(
                "QueueRunFrame", [request.Profile.Thinking], cancellationToken);

            long? assistantMessageId = null;
            while (true)
            {
                var ev = await driver.Events.ReadAsync(cancellationToken);
                await HandleBackendEventAsync(ev, sessionId, cancellationToken);

                if (ev.Kind == GlobalEvent.EventKind.MessageAppended &&
                    ev.Message is { Kind: Message.MessageKind.Assistant } message)
                {
                    assistantMessageId = message.Id;
                }
                else if (ev.Kind == GlobalEvent.EventKind.ChatFrameFailed)
                {
                    Exception error = ev.Error is null
                        ? new InvalidOperationException(
                            "The backend reported a chat frame failure without details.")
                        : new BackendCommandException(ev.Error);
                    return new FrameResult(null, error);
                }
                else if (ev.Kind == GlobalEvent.EventKind.ChatFrameFinished)
                {
                    if (assistantMessageId is not { } id)
                    {
                        return new FrameResult(null, null);
                    }
                    var completed = await driver.SendAsync<Message>(
                        "GetMessageById",
                        [id.ToString(CultureInfo.InvariantCulture)],
                        cancellationToken);
                    return new FrameResult(completed, null);
                }
            }
        }

        private async Task ProcessToolCallsAsync(Message[] pending,
            string sessionId, CancellationToken cancellationToken)
        {
            foreach (var message in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var call = ToToolCall(message);
                ToolDecision decision;
                if (!_allowedTools.Contains(call.Name) ||
                    request.ToolPolicy is null)
                {
                    decision = ToolDecision.Deny;
                }
                else
                {
                    decision = await request.ToolPolicy.DecideAsync(
                        call,
                        new AgentToolCallContext(runId, sessionId, _step),
                        cancellationToken)
                        ?? throw new InvalidOperationException(
                            "The tool policy returned no decision.");
                }

                await EmitAsync(new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallDecided,
                    RunId = runId,
                    SessionId = sessionId,
                    Step = _step,
                    ToolCall = call,
                    Decision = decision
                });
                cancellationToken.ThrowIfCancellationRequested();

                AgentToolResult result;
                switch (decision.Kind)
                {
                    case ToolDecisionKind.Run:
                        result = await RunToolcallAsync(
                            call, sessionId, cancellationToken);
                        break;
                    case ToolDecisionKind.Deny:
                        var denyResults = await driver.SendAsync<Message[]>(
                            "DenyToolcall", [call.Id], cancellationToken);
                        result = ToToolResult(denyResults.Single());
                        break;
                    case ToolDecisionKind.ExternalResult:
                        var content = decision.Content
                            ?? throw new InvalidOperationException(
                                "An external tool result requires content.");
                        var resultId = await driver.SendAsync<long>(
                            "AddToolcallResultMessage",
                            [call.Id, content], cancellationToken);
                        result = new AgentToolResult(call.Id, content, resultId);
                        break;
                    default:
                        throw new InvalidOperationException(
                            $"Unsupported tool decision '{decision.Kind}'.");
                }
                await DrainBackendEventsAsync(sessionId, cancellationToken);

                await EmitAsync(new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallCompleted,
                    RunId = runId,
                    SessionId = sessionId,
                    Step = _step,
                    ToolCall = call,
                    ToolResult = result
                });
            }
        }

        private async Task<AgentToolResult> RunToolcallAsync(
            AgentToolCall call, string sessionId,
            CancellationToken cancellationToken)
        {
            var requestId = (await driver.SendAsync<string[]>(
                "RunToolcall", [call.Id], cancellationToken)).Single();
            while (true)
            {
                var ev = await driver.Events.ReadAsync(cancellationToken);
                await HandleBackendEventAsync(ev, sessionId, cancellationToken);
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

        private async Task DrainBackendEventsAsync(string sessionId,
            CancellationToken cancellationToken)
        {
            while (driver.Events.TryRead(out var ev))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await HandleBackendEventAsync(ev, sessionId, cancellationToken);
            }
        }

        private async Task HandleBackendEventAsync(GlobalEvent ev,
            string sessionId, CancellationToken cancellationToken)
        {
            await EmitAsync(new AgentEvent
            {
                Kind = AgentEventKind.BackendEvent,
                RunId = runId,
                SessionId = sessionId,
                Step = _step,
                BackendEvent = ev
            });

            if (ev.Kind == GlobalEvent.EventKind.MessageChunkAppended &&
                ev.Chunk is { } chunk && request.OnChunk is not null)
            {
                await request.OnChunk(new AgentChunk(
                    runId,
                    sessionId,
                    _step,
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
                    _step,
                    ev.CustomType ?? "",
                    ev.CustomId ?? "",
                    ev.CustomPayload ?? ""), cancellationToken);
            }
        }

        private async Task<AgentRunResult> CompleteAsync(string sessionId,
            AgentRunOutcome outcome, Message? message = null,
            Exception? error = null)
        {
            var result = new AgentRunResult
            {
                RunId = runId,
                SessionId = sessionId,
                Outcome = outcome,
                Steps = _step,
                Text = message?.Content,
                FinishReason = message?.FinishReason,
                Error = error
            };
            var kind = outcome switch
            {
                AgentRunOutcome.Completed => AgentEventKind.RunCompleted,
                AgentRunOutcome.MaxStepsReached => AgentEventKind.RunCompleted,
                AgentRunOutcome.Cancelled => AgentEventKind.RunCancelled,
                AgentRunOutcome.Failed => AgentEventKind.RunFailed,
                _ => throw new InvalidOperationException(
                    $"Unsupported run outcome '{outcome}'.")
            };
            await EmitAsync(new AgentEvent
            {
                Kind = kind,
                RunId = runId,
                SessionId = sessionId,
                Step = _step,
                Result = result
            });
            return result;
        }

        private AgentEvent NewEvent(AgentEventKind kind)
        {
            return new AgentEvent
            {
                Kind = kind,
                RunId = runId,
                SessionId = driver.SessionId,
                Step = _step
            };
        }

        private async Task EmitAsync(AgentEvent agentEvent)
        {
            if (request.Observer is not null)
            {
                await request.Observer.OnEventAsync(agentEvent);
            }
        }

        private static AgentToolCall ToToolCall(Message message)
        {
            return new AgentToolCall(
                message.ToolCallId ?? "",
                message.ToolCallFuncName ?? "",
                message.ToolCallFuncArgs ?? "");
        }

        private static AgentToolResult ToToolResult(Message message)
        {
            return new AgentToolResult(
                message.ToolCallId ?? "",
                message.Content ?? "",
                message.Id);
        }

        private sealed record FrameResult(Message? Message, Exception? Error);
    }
}
