using Mochi.Backend.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("CreateSession")]
    internal class CreateSessionCommand(
        SessionManagerService _manager
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            return await _manager.CreateSessionAsync(cancellationToken);
        }
    }
}
