using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetSessionId")]
    internal class GetSessionIdCommand(
        SessionInstanceService _session
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            return _session.CurrentSessionId;
        }
    }
}
