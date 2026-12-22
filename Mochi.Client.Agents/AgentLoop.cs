using Mochi.Client.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Globalization;
using System.Text.Json;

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
                if (isNewSession &&
                    !string.IsNullOrWhiteSpace(request.Profile.Instructions))
                {
                    await driver.SendAsync<long>(
                        "AddSystemText", [request.Profile.Instructions], cancellationToken);
                }

                var firstStep = true;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _step++;
                    await EmitAsync(NewEvent(AgentEventKind.StepStarted));
                    string[] args = firstStep
                        ? [
                            request.Prompt,
                            request.Profile.Thinking,
                            request.Profile.MaxSteps.ToString(
                                CultureInfo.InvariantCulture)
                        ]
                        : [];
                    firstStep = false;
                    var step = await SendStepAsync(args, cancellationToken);
                    _step = step.Step;
                    await EmitToolActionsAsync(step.ToolActions, sessionId);

                    switch (step.Outcome)
                    {
                        case AgentStepOutcome.Continuing:
                            continue;
                        case AgentStepOutcome.WaitingForTools:
                            await ProcessPendingToolCallsAsync(
                                step.PendingToolCalls, sessionId, cancellationToken);
                            continue;
                        case AgentStepOutcome.Completed:
                            return await CompleteAsync(sessionId,
                                AgentRunOutcome.Completed, step.Text,
                                step.FinishReason, steps: step.Step);
                        case AgentStepOutcome.MaxStepsReached:
                            return await CompleteAsync(sessionId,
                                AgentRunOutcome.MaxStepsReached, step.Text,
                                step.FinishReason, steps: step.Step);
                        case AgentStepOutcome.Failed:
                            Exception error = step.Error is null
                                ? new InvalidOperationException(
                                    "The backend reported an agent step failure without details.")
                                : new BackendCommandException(step.Error);
                            return await CompleteAsync(sessionId,
                                AgentRunOutcome.Failed, step.Text,
                                step.FinishReason, error: error, steps: step.Step);
                        case AgentStepOutcome.Paused:
                            return await CompleteAsync(sessionId,
                                AgentRunOutcome.Paused, step.Text,
                                step.FinishReason, steps: step.Step);
                        default:
                            throw new InvalidOperationException(
                                $"Unsupported agent step outcome '{step.Outcome}'.");
                    }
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

            var known = tools.Select(tool => tool.Name).ToArray();
            var defaults = new AgentToolDefaults
            {
                Allow = request.ToolPolicy is RunAllowedToolsPolicy
                    ? [.. _allowedTools]
                    : [],
                Deny = request.ToolPolicy switch
                {
                    null => known,
                    _ => known
                        .Where(name => !_allowedTools.Contains(name))
                        .ToArray()
                }
            };
            await driver.SendAsync<AgentToolDefaults>(
                "SetAgentToolDefaults",
                [JsonSerializer.Serialize(defaults)], cancellationToken);
        }

        private async Task<AgentStepResult> SendStepAsync(string[] args,
            CancellationToken cancellationToken)
        {
            using var pumpStop =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pump = PumpEventsAsync(pumpStop.Token);
            var send = driver.SendAsync<AgentStepResult>(
                "StepAgent", args, CancellationToken.None);
            try
            {
                var result = await send.WaitAsync(cancellationToken);
                pumpStop.Cancel();
                try
                {
                    await pump;
                }
                catch (OperationCanceledException)
                    when (!cancellationToken.IsCancellationRequested)
                {
                }
                await DrainBackendEventsAsync(driver.SessionId, cancellationToken);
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

        private async Task PumpEventsAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                GlobalEvent ev;
                try
                {
                    ev = await driver.Events.ReadAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                await HandleBackendEventAsync(
                    ev, driver.SessionId, cancellationToken);
            }
        }

        private async Task EmitToolActionsAsync(AgentToolAction[] actions,
            string sessionId)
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
                        Step = _step,
                        ToolCall = call,
                        ToolResult = action.Result is null
                            ? null
                            : ToToolResult(action.Result)
                    });
                    continue;
                }

                await EmitAsync(new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallDecided,
                    RunId = runId,
                    SessionId = sessionId,
                    Step = _step,
                    ToolCall = call,
                    Decision = action.Kind == AgentToolActionKind.Run
                        ? ToolDecision.Run
                        : ToolDecision.Deny
                });
                if (action.Result is not null)
                {
                    await EmitAsync(new AgentEvent
                    {
                        Kind = AgentEventKind.ToolCallCompleted,
                        RunId = runId,
                        SessionId = sessionId,
                        Step = _step,
                        ToolCall = call,
                        ToolResult = ToToolResult(action.Result)
                    });
                }
            }
        }

        private async Task ProcessPendingToolCallsAsync(Message[] pending,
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
            AgentRunOutcome outcome, string? text = null,
            string? finishReason = null, Exception? error = null,
            int? steps = null)
        {
            var result = new AgentRunResult
            {
                RunId = runId,
                SessionId = sessionId,
                Outcome = outcome,
                Steps = steps ?? _step,
                Text = text,
                FinishReason = finishReason,
                Error = error
            };
            var kind = outcome switch
            {
                AgentRunOutcome.Completed => AgentEventKind.RunCompleted,
                AgentRunOutcome.MaxStepsReached => AgentEventKind.RunCompleted,
                AgentRunOutcome.Cancelled => AgentEventKind.RunCancelled,
                AgentRunOutcome.Failed => AgentEventKind.RunFailed,
                AgentRunOutcome.Paused => AgentEventKind.RunPaused,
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
    }
}
