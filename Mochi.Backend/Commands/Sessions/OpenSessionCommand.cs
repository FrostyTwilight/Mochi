using Mochi.Backend.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record OpenSessionArgs(string SessionId);

    [Command("OpenSession")]
    internal class OpenSessionCommand(
        SessionManagerService _manager
        ) : CommandBase<OpenSessionArgs>
    {
        public override async Task<object?> Execute(OpenSessionArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            await _manager.OpenSessionAsync(args.SessionId, cancellationToken);
            return args.SessionId;
        }
    }
}
