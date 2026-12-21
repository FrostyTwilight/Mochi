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
        public static IServiceCollection AddCommands(this IServiceCollection collection)
        {
            foreach(var v in typeof(ServiceUtils).Assembly.GetTypes())
            {
                if (v.IsSubclassOf(typeof(CommandBase)) &&
                    v.GetCustomAttributes<CommandAttribute>().Any())
                {
                    collection.AddTransient(v);
                }
            }
            return collection;
        }
        public static IServiceCollection AddCommand<T>(this IServiceCollection collection) where T : CommandBase
        {
            collection.AddTransient<T>();
            return collection;
        }

        public static IServiceCollection AddTools(this IServiceCollection collection)
        {
            foreach (var type in typeof(ServiceUtils).Assembly.GetTypes())
            {
                if (!type.IsAbstract && typeof(ITool).IsAssignableFrom(type))
                {
                    collection.AddScoped(typeof(ITool), type);
                }
            }
            return collection;
        }
    }
}
