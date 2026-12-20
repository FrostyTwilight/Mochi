using Mochi.Backend.Data;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands
{
    [Command("SetHumanOutput")]
    [Command("SetHunmanOutput")]
    internal class SetHumanOutputCommand(
        AppGlobalContext _context
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            var b = bool.Parse(args[0]);
            _context.JsonSerializerOptions = new(_context.JsonSerializerOptions)
            {
                WriteIndented = b
            };
            return b;
        }
    }
}
