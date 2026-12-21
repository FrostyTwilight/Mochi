using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Commands;
using Mochi.Backend.Data;
using Mochi.Protocol.Backend;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace Mochi.Backend.Services
{
    internal class CommandExecutorService
    {
        private readonly Dictionary<string, Type> commands = [];
        private readonly AppGlobalContext _context;

        public CommandExecutorService(AppGlobalContext context)
        {
            _context = context;

            foreach(var v in typeof(CommandExecutorService).Assembly.GetTypes())
            {
                foreach (var attr in v.GetCustomAttributes<CommandAttribute>())
                {
                    commands.Add(attr.Name.ToLowerOrdinal(), v);
                }
            }
        }

        public string[] GetCommandNames()
        {
            return commands.Values
                .Distinct()
                .SelectMany(type => type.GetCustomAttributes<CommandAttribute>())
                .Select(attribute => attribute.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public async Task Execute(BackendCommand command, TextWriter output, TextWriter err,
            CancellationToken cancellationToken)
        {
            object? result;
            try
            {
                var commandType = commands[command.Name.ToLowerOrdinal()];
                var inst = (CommandBase)_context.CommandProvider.GetRequiredService(commandType);
                result = await inst.Execute(command.Args, err, cancellationToken);
            }
            catch (Exception ex)
            {
                await BackendProtocol.WriteErrorAsync(output, ex,
                    _context.JsonSerializerOptions);
                // The error response is the command result; keep serving later commands.
                return;
            }

            await BackendProtocol.WriteResultAsync(output, result,
                _context.JsonSerializerOptions, cancellationToken);
        }
    }
}
