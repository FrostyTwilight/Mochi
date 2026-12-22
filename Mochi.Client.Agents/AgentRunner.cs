using Mochi.Client.Sessions;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using System.Globalization;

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
            if (driver.SessionId is null)
            {
                throw new ArgumentException(
                    "An agent run requires a session-bound driver.",
                    nameof(driver));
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

        private static async Task<AgentRunResult> RunCoreAsync(
            AgentRunRequest request, SessionDriver driver, bool isNewSession,
            bool ownsDriver, CancellationToken cancellationToken)
        {
            if (!driver.TryBeginRun())
            {
                throw new InvalidOperationException(
                    "The session driver already has an active run or is no longer active.");
            }

            var runId = Guid.NewGuid();
            var sessionId = driver.SessionId!;
            var events = new AgentEventReporter(request, runId, sessionId);
            var transport = new AgentStepTransport(driver, events);
            var step = 0;
            try
            {
                await events.RunStartedAsync();
                await AgentToolConfigurator.ConfigureAsync(
                    driver, request, cancellationToken);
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
                    await events.StepStartedAsync(step);
                    string[] args = firstStep
                        ? [
                            request.Prompt,
                            request.Profile.Thinking,
                            request.Profile.MaxSteps.ToString(
                                CultureInfo.InvariantCulture)
                        ]
                        : [];
                    firstStep = false;
                    var result = await transport.SendStepAsync(
                        args, step, cancellationToken);
                    step = result.Step;
                    events.Step = step;
                    await events.ToolActionsAsync(result.ToolActions);

                    switch (result.Outcome)
                    {
                        case AgentStepOutcome.Continuing:
                            continue;
                        case AgentStepOutcome.WaitingForTools:
                            await AgentToolPolicyRunner.ProcessPendingAsync(
                                transport, events, request,
                                result.PendingToolCalls, runId, sessionId, step,
                                cancellationToken);
                            continue;
                        case AgentStepOutcome.Completed:
                            return await CompleteAsync(events, runId, sessionId,
                                AgentRunOutcome.Completed, result.Text,
                                result.FinishReason, steps: result.Step);
                        case AgentStepOutcome.MaxStepsReached:
                            return await CompleteAsync(events, runId, sessionId,
                                AgentRunOutcome.MaxStepsReached, result.Text,
                                result.FinishReason, steps: result.Step);
                        case AgentStepOutcome.Paused:
                            return await CompleteAsync(events, runId, sessionId,
                                AgentRunOutcome.Paused, result.Text,
                                result.FinishReason, steps: result.Step);
                        case AgentStepOutcome.Failed:
                            Exception error = result.Error is null
                                ? new InvalidOperationException(
                                    "The backend reported an agent step failure without details.")
                                : new BackendCommandException(result.Error);
                            return await CompleteAsync(events, runId, sessionId,
                                AgentRunOutcome.Failed, result.Text,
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
                return await CompleteAsync(events, runId, sessionId,
                    AgentRunOutcome.Cancelled, steps: step);
            }
            catch (Exception exception)
            {
                return await CompleteAsync(events, runId, sessionId,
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

        private static async Task<AgentRunResult> CompleteAsync(
            AgentEventReporter events, Guid runId, string sessionId,
            AgentRunOutcome outcome, string? text = null,
            string? finishReason = null, Exception? error = null, int steps = 0)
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
            await events.CompleteAsync(result);
            return result;
        }
    }
}
