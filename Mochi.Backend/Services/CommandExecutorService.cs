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
        private readonly Dictionary<string, Type> _commands = [];
        private readonly AppGlobalContext _context;
        private readonly BackendOutputService _output;
        private readonly BackendStateService _state;

        public CommandExecutorService(
            AppGlobalContext context,
            BackendOutputService output,
            BackendStateService state)
        {
            _context = context;
            _output = output;
            _state = state;

            foreach (var commandType in ServiceUtils.GetCommandTypes())
            {
                foreach (var attribute in commandType.GetCustomAttributes<CommandAttribute>())
                {
                    _commands.Add(attribute.Name.ToLowerOrdinal(), commandType);
                }
            }
        }

        public string[] GetCommandNames()
        {
            return _commands.Values
                .Distinct()
                .SelectMany(type => type.GetCustomAttributes<CommandAttribute>())
                .Select(attribute => attribute.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        public async Task Execute(BackendCommand command, TextWriter err,
            CancellationToken cancellationToken)
        {
            object? result;
            try
            {
                var commandType = _commands[command.Name.ToLowerOrdinal()];
                if (commandType.GetCustomAttributes<CommandAttribute>()
                    .Any(attribute => attribute.Hot))
                {
                    _state.MarkHot();
                }
                var instance = (CommandBase)_context.CommandProvider.GetRequiredService(commandType);
                var arguments = CommandArgumentParser.Parse(instance.ArgumentsType, command.Args);
                result = await instance.Execute(arguments, err, cancellationToken);
            }
            catch (Exception ex)
            {
                _output.WriteError(ex);
                // The error response is the command result; keep serving later commands.
                return;
            }

            _output.WriteResult(result);
        }
    }
}
