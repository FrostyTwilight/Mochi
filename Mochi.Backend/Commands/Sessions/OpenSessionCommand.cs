using Mochi.Backend.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("OpenSession")]
    internal class OpenSessionCommand(
        SessionManagerService _manager
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            var id = args[0];
            await _manager.OpenSessionAsync(id);
            return id;
        }
    }
}
