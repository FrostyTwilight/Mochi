using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mochi.Client.Sessions
{
    public static class SessionRuntimeServiceCollectionExtensions
    {
        public static IServiceCollection AddMochiClientSessions(
            this IServiceCollection services,
            Action<SessionRuntimeOptions> configure)
        {
            ArgumentNullException.ThrowIfNull(services);
            ArgumentNullException.ThrowIfNull(configure);

            services.AddOptions<SessionRuntimeOptions>().Configure(configure);
            services.AddOptions<SessionDriverManagerOptions>();
            services.TryAddSingleton<IBackendFactory, BackendFactory>();
            services.TryAddSingleton<TimeProvider>(TimeProvider.System);
            services.TryAddSingleton<SessionDriverManager>();
            services.TryAddSingleton<ISessionRuntime, SessionRuntime>();
            return services;
        }
    }
}
