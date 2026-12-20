using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions.Events
{
    [Command("ClearMessageEvents")]
    internal class ClearMessageEventsCommand(
        SessionMessageManagerService _messages
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            _messages.ClearEvents();
            return null;
        }
    }
}
