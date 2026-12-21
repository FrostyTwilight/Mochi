using Mochi.Backend.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record QuerySessionsArgs(string[] Terms);

    [Command("QuerySessions")]
    internal class QuerySessionsCommand(
        SessionManagerService _manager
        ) : CommandBase<QuerySessionsArgs>
    {
        public override async Task<object?> Execute(QuerySessionsArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            var search = args.Terms.Length > 0 ? string.Join(' ', args.Terms) : null;
            return await _manager.QuerySessionsAsync(search, cancellationToken);
        }
    }
}
