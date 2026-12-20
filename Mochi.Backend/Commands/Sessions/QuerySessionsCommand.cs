using Mochi.Backend.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("QuerySessions")]
    internal class QuerySessionsCommand(
        SessionManagerService _manager
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            var search = args.Length > 0 ? string.Join(' ', args) : null;
            return await _manager.QuerySessionsAsync(search, cancellationToken);
        }
    }
}
