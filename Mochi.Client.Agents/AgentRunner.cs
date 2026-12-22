using Mochi.Client.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Globalization;
using System.Text.Json;

namespace Mochi.Client.Agents
{
    public sealed class AgentRunner : IAgentRunner
    {
        private readonly ISessionRuntime _runtime;

        public AgentRunner(ISessionRuntime runtime)
        {
            _runtime = runtime;
        }

        public async Task<AgentRunResult> RunAsync(AgentRunRequest request,
            CancellationToken cancellationToken = default)
        {
            ValidateRequest(request);

            SessionDriver driver;
            if (request.SessionId is null)
            {
                driver = request.BackendProfile is null
                    ? await _runtime.CreateSessionAsync(cancellationToken)
                    : await _runtime.CreateSessionAsync(
                        request.BackendProfile, cancellationToken);
            }
            else
            {
                driver = request.BackendProfile is null
                    ? await _runtime.OpenSessionAsync(
                        request.SessionId, cancellationToken)
                    : await _runtime.OpenSessionAsync(
                        request.SessionId, request.BackendProfile, cancellationToken);
            }
            try
            {
                return await RunCoreAsync(request, driver,
                    isNewSession: request.SessionId is null,
                    ownsDriver: true, cancellationToken);
            }
            catch
            {
                await driver.DisposeAsync();
                throw;
            }
        }

        public async Task<AgentRunResult> RunAsync(AgentRunRequest request,
            SessionDriver driver, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(driver);
            ValidateRequest(request);
            if (request.BackendProfile is not null)
            {
                throw new ArgumentException(
                    "BackendProfile cannot be used with a supplied driver.",
                    nameof(request));
            }
            if (request.SessionId is not null &&
                Guid.Parse(request.SessionId).ToString("N") != driver.SessionId)
            {
                throw new ArgumentException(
                    "The request's session id does not match the supplied driver.",
                    nameof(request));
            }

            return await RunCoreAsync(request, driver,
                isNewSession: false, ownsDriver: false, cancellationToken);
        }

        private static void ValidateRequest(AgentRunRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(request.Profile);
            if (request.Profile.MaxSteps <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request), "AgentProfile.MaxSteps must be positive.");
            }
        }

        private async Task<AgentRunResult> RunCoreAsync(AgentRunRequest request,
            SessionDriver driver, bool isNewSession, bool ownsDriver,
            CancellationToken cancellationToken)
        {
            if (!driver.TryBeginRun())
            {
                throw new InvalidOperationException(
                    "The session driver already has an active run or is no longer active.");
            }

            var runId = Guid.NewGuid();
            var sessionId = driver.SessionId;
            var allowedTools = new HashSet<string>(
                request.Profile.AllowedTools, StringComparer.Ordinal);
            var step = 0;
            try
            {
                await EmitAsync(request.Observer, new AgentEvent
                {
                    Kind = AgentEventKind.RunStarted,
                    RunId = runId,
                    SessionId = sessionId
                });
                await ConfigureToolsAsync(driver, request, allowedTools,
                    cancellationToken);
                if (isNewSession &&
                    !string.IsNullOrWhiteSpace(request.Profile.Instructions))
                {
                    await driver.SendAsync<long>(
                        "AddSystemText", [request.Profile.Instructions],
                        cancellationToken);
                }

                var firstStep = true;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    step++;
                    await EmitAsync(request.Observer, new AgentEvent
                    {
                        Kind = AgentEventKind.StepStarted,
                        RunId = runId,
                        SessionId = sessionId,
                        Step = step
                    });
                    string[] args = firstStep
                        ? [
                            request.Prompt,
                            request.Profile.Thinking,
                            request.Profile.MaxSteps.ToString(
                                CultureInfo.InvariantCulture)
                        ]
                        : [];
                    firstStep = false;
                    var result = await SendStepAsync(driver, request, args,
                        runId, sessionId, step, cancellationToken);
                    step = result.Step;
                    await EmitToolActionsAsync(request.Observer,
                        result.ToolActions, runId, sessionId, step);

                    switch (result.Outcome)
                    {
                        case AgentStepOutcome.Continuing:
                            continue;
                        case AgentStepOutcome.WaitingForTools:
                            await ProcessPendingToolCallsAsync(driver, request,
                                result.PendingToolCalls, runId, sessionId, step,
                                cancellationToken);
                            continue;
                        case AgentStepOutcome.Completed:
                            return await CompleteAsync(request.Observer, runId,
                                sessionId, AgentRunOutcome.Completed,
                                result.Text, result.FinishReason,
                                steps: result.Step);
                        case AgentStepOutcome.MaxStepsReached:
                            return await CompleteAsync(request.Observer, runId,
                                sessionId, AgentRunOutcome.MaxStepsReached,
                                result.Text, result.FinishReason,
                                steps: result.Step);
                        case AgentStepOutcome.Paused:
                            return await CompleteAsync(request.Observer, runId,
                                sessionId, AgentRunOutcome.Paused,
                                result.Text, result.FinishReason,
                                steps: result.Step);
                        case AgentStepOutcome.Failed:
                            Exception error = result.Error is null
                                ? new InvalidOperationException(
                                    "The backend reported an agent step failure without details.")
                                : new BackendCommandException(result.Error);
                            return await CompleteAsync(request.Observer, runId,
                                sessionId, AgentRunOutcome.Failed, result.Text,
                                result.FinishReason, error: error,
                                steps: result.Step);
                        default:
                            throw new InvalidOperationException(
                                $"Unsupported agent step outcome '{result.Outcome}'.");
                    }
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                await driver.ForceStopBackendAsync(CancellationToken.None);
                return await CompleteAsync(request.Observer, runId, sessionId,
                    AgentRunOutcome.Cancelled, steps: step);
            }
            catch (Exception exception)
            {
                return await CompleteAsync(request.Observer, runId, sessionId,
                    AgentRunOutcome.Failed, error: exception, steps: step);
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

        private static async Task ConfigureToolsAsync(SessionDriver driver,
            AgentRunRequest request, HashSet<string> allowedTools,
            CancellationToken cancellationToken)
        {
            var tools = await driver.SendAsync<ToolStatus[]>(
                "GetTools", cancellationToken);
            var toDisable = tools
                .Where(tool => tool.IsEnabled && !allowedTools.Contains(tool.Name))
                .Select(tool => tool.Name)
                .ToArray();
            var toEnable = allowedTools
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

            var defaults = new AgentToolDefaults
            {
                Allow = [.. allowedTools],
                Deny = tools
                    .Where(tool => !allowedTools.Contains(tool.Name))
                    .Select(tool => tool.Name)
                    .ToArray()
            };
            await driver.SendAsync<AgentToolDefaults>(
                "SetAgentToolDefaults",
                [JsonSerializer.Serialize(defaults)], cancellationToken);
        }

        private static async Task<AgentStepResult> SendStepAsync(
            SessionDriver driver, AgentRunRequest request, string[] args,
            Guid runId, string sessionId, int step,
            CancellationToken cancellationToken)
        {
            using var pumpStop =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pump = PumpEventsAsync(driver, request, runId, sessionId, step,
                pumpStop.Token);
            var send = driver.SendAsync<AgentStepResult>(
                "StepAgent", args, CancellationToken.None);
            try
            {
                var result = await send.WaitAsync(cancellationToken);
                pumpStop.Cancel();
                await pump;
                await DrainBackendEventsAsync(driver, request, runId, sessionId,
                    step, cancellationToken);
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

        private static async Task PumpEventsAsync(SessionDriver driver,
            AgentRunRequest request, Guid runId, string sessionId, int step,
            CancellationToken cancellationToken)
        {
            try
            {
                while (true)
                {
                    var ev = await driver.Events.ReadAsync(cancellationToken);
                    await HandleBackendEventAsync(
                        ev, request, runId, sessionId, step, cancellationToken);
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
            }
        }

        private static async Task EmitToolActionsAsync(IAgentObserver? observer,
            AgentToolAction[] actions, Guid runId, string sessionId, int step)
        {
            foreach (var action in actions)
            {
                var call = new AgentToolCall(
                    action.ToolCallId, action.ToolName, action.ToolArguments);
                if (action.Kind == AgentToolActionKind.Cancelled)
                {
                    await EmitAsync(observer, new AgentEvent
                    {
                        Kind = AgentEventKind.ToolCallCancelled,
                        RunId = runId,
                        SessionId = sessionId,
                        Step = step,
                        ToolCall = call,
                        ToolResult = action.Result is null
                            ? null
                            : ToToolResult(action.Result)
                    });
                    continue;
                }

                await EmitAsync(observer, new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallDecided,
                    RunId = runId,
                    SessionId = sessionId,
                    Step = step,
                    ToolCall = call,
                    Decision = action.Kind == AgentToolActionKind.Run
                        ? ToolDecision.Run
                        : ToolDecision.Deny
                });
                if (action.Result is not null)
                {
                    await EmitAsync(observer, new AgentEvent
                    {
                        Kind = AgentEventKind.ToolCallCompleted,
                        RunId = runId,
                        SessionId = sessionId,
                        Step = step,
                        ToolCall = call,
                        ToolResult = ToToolResult(action.Result)
                    });
                }
            }
        }

        private static async Task ProcessPendingToolCallsAsync(
            SessionDriver driver, AgentRunRequest request,
            Message[] pending, Guid runId, string sessionId, int step,
            CancellationToken cancellationToken)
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
                await EmitAsync(request.Observer, new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallDecided,
                    RunId = runId,
                    SessionId = sessionId,
                    Step = step,
                    ToolCall = call,
                    Decision = decision
                });
                cancellationToken.ThrowIfCancellationRequested();

                AgentToolResult result;
                switch (decision.Kind)
                {
                    case ToolDecisionKind.Run:
                        result = await RunToolcallAsync(
                            driver, call, request, runId, sessionId, step,
                            cancellationToken);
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
                await DrainBackendEventsAsync(driver, request, runId, sessionId,
                    step, cancellationToken);

                await EmitAsync(request.Observer, new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallCompleted,
                    RunId = runId,
                    SessionId = sessionId,
                    Step = step,
                    ToolCall = call,
                    ToolResult = result
                });
            }
        }

        private static async Task<AgentToolResult> RunToolcallAsync(
            SessionDriver driver, AgentToolCall call, AgentRunRequest request,
            Guid runId, string sessionId, int step,
            CancellationToken cancellationToken)
        {
            var requestId = (await driver.SendAsync<string[]>(
                "RunToolcall", [call.Id], cancellationToken)).Single();
            while (true)
            {
                var ev = await driver.Events.ReadAsync(cancellationToken);
                await HandleBackendEventAsync(ev, request, runId, sessionId,
                    step, cancellationToken);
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

        private static async Task DrainBackendEventsAsync(SessionDriver driver,
            AgentRunRequest request, Guid runId, string sessionId, int step,
            CancellationToken cancellationToken)
        {
            while (driver.Events.TryRead(out var ev))
            {
                cancellationToken.ThrowIfCancellationRequested();
                await HandleBackendEventAsync(
                    ev, request, runId, sessionId, step, cancellationToken);
            }
        }

        private static async Task HandleBackendEventAsync(GlobalEvent ev,
            AgentRunRequest request, Guid runId, string sessionId, int step,
            CancellationToken cancellationToken)
        {
            await EmitAsync(request.Observer, new AgentEvent
            {
                Kind = AgentEventKind.BackendEvent,
                RunId = runId,
                SessionId = sessionId,
                Step = step,
                BackendEvent = ev
            });

            if (ev.Kind == GlobalEvent.EventKind.MessageChunkAppended &&
                ev.Chunk is { } chunk && request.OnChunk is not null)
            {
                await request.OnChunk(new AgentChunk(
                    runId,
                    sessionId,
                    step,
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
                    step,
                    ev.CustomType ?? "",
                    ev.CustomId ?? "",
                    ev.CustomPayload ?? ""), cancellationToken);
            }
        }

        private static async Task<AgentRunResult> CompleteAsync(
            IAgentObserver? observer, Guid runId, string sessionId,
            AgentRunOutcome outcome, string? text = null,
            string? finishReason = null, Exception? error = null,
            int steps = 0)
        {
            var result = new AgentRunResult
            {
                RunId = runId,
                SessionId = sessionId,
                Outcome = outcome,
                Steps = steps,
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
            await EmitAsync(observer, new AgentEvent
            {
                Kind = kind,
                RunId = runId,
                SessionId = sessionId,
                Step = steps,
                Result = result
            });
            return result;
        }

        private static async Task EmitAsync(IAgentObserver? observer,
            AgentEvent agentEvent)
        {
            if (observer is not null)
            {
                await observer.OnEventAsync(agentEvent);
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
