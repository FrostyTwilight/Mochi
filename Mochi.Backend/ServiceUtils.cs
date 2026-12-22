using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Abstractions;
using Mochi.Backend.Commands;
using Mochi.Backend.Services.Tools;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace Mochi.Backend
{
    internal static class ServiceUtils
    {
        public static IServiceCollection AddCommands(this IServiceCollection services)
        {
            foreach (var commandType in GetCommandTypes())
            {
                services.AddTransient(commandType);
            }
            return services;
        }

        public static IEnumerable<Type> GetCommandTypes()
        {
            return typeof(ServiceUtils).Assembly.GetTypes()
                .Where(type => type.IsSubclassOf(typeof(CommandBase)) &&
                    type.GetCustomAttributes<CommandAttribute>().Any());
        }

        public static IServiceCollection AddTools(this IServiceCollection services)
        {
            foreach (var type in typeof(ServiceUtils).Assembly.GetTypes())
            {
                if (!type.IsAbstract && typeof(ITool).IsAssignableFrom(type))
                {
                    services.AddScoped(typeof(ITool), type);
                }
            }
            return services;
        }
    }
}
