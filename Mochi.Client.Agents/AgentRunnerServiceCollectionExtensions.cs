using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mochi.Client.Agents
{
    public static class AgentRunnerServiceCollectionExtensions
    {
        public static IServiceCollection AddMochiClientAgents(
            this IServiceCollection services)
        {
            ArgumentNullException.ThrowIfNull(services);
            services.TryAddSingleton<IAgentRunner, AgentRunner>();
            return services;
        }
    }
}
