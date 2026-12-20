using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetMessages")]
    internal class GetMessagesCommand(
        SessionMessageManagerService _message
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            var skip = int.Parse(args[0]);
            var count = int.Parse(args[1]);
            var array = await _message.GetLastMessagesAsync(skip, count);
            return array;
        }
    }
}
