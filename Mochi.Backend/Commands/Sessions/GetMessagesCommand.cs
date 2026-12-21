using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record GetMessagesArgs(int Skip, int Count);

    [Command("GetMessages")]
    internal class GetMessagesCommand(
        SessionMessageManagerService _message
        ) : CommandBase<GetMessagesArgs>
    {
        public override async Task<object?> Execute(GetMessagesArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            var array = await _message.GetLastMessagesAsync(args.Skip, args.Count);
            return array;
        }
    }
}
