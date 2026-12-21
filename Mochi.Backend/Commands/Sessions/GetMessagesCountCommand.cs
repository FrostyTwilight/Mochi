using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetMessagesCount")]
    internal class GetMessagesCountCommand(
        SessionMessageManagerService _message
        ) : NoArgumentCommand
    {
        public override async Task<object?> Execute(TextWriter err, CancellationToken cancellationToken)
        {
            return (await _message.GetMessagesCountAsync());
        }
    }
}
