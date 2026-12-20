using Microsoft.Extensions.DependencyInjection;
using Mochi.Backend.Commands;
using Mochi.Backend.Data;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Text.Json;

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
                if(v.GetCustomAttribute<CommandAttribute>() is not { } attr)
                {
                    continue;
                }
                commands.Add(attr.Name.ToLowerOrdinal(), v);
            }
        }

        public async Task Execute(string[] args, TextWriter output, TextWriter err, CancellationToken cancellationToken)
        {
            var command = args[0].ToLowerOrdinal();
            var commandType = commands[command];
            var inst = (CommandBase)_context.CommandProvider.GetRequiredService(commandType);
            var result = await inst.Execute(args[1..], err, cancellationToken);

            await output.WriteLineAsync(JsonSerializer.Serialize(new { ok = 1, result },
                _context.JsonSerializerOptions), cancellationToken);
            await output.WriteLineAsync(cancellationToken);
        }
    }
}
