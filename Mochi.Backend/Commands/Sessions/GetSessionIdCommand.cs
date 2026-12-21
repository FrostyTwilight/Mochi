using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetSessionId")]
    internal class GetSessionIdCommand(
        SessionInstanceService _session
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err, CancellationToken cancellationToken)
        {
            return Task.FromResult<object?>(_session.CurrentSessionId);
        }
    }
}
