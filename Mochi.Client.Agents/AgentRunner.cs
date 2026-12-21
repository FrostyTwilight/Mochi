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
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(request.Profile);
            if (request.Profile.MaxSteps <= 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(request), "AgentProfile.MaxSteps must be positive.");
            }

            var driver = request.SessionId is null
                ? await _runtime.CreateSessionAsync(cancellationToken)
                : await _runtime.OpenSessionAsync(request.SessionId, cancellationToken);
            try
            {
                var loop = new AgentLoop(driver, request, Guid.NewGuid());
                return await loop.RunAsync(cancellationToken);
            }
            catch
            {
                await driver.DisposeAsync();
                throw;
            }
        }
    }
}
