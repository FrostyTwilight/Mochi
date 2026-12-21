using Mochi.Client.Sessions;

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
                var loop = new AgentLoop(driver, request, Guid.NewGuid(),
                    isNewSession: request.SessionId is null,
                    ownsDriver: true);
                return await loop.RunAsync(cancellationToken);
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

            var loop = new AgentLoop(driver, request, Guid.NewGuid(),
                isNewSession: false,
                ownsDriver: false);
            return await loop.RunAsync(cancellationToken);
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
    }
}
