using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("StopFrame")]
    internal class StopFrameCommand(
        AIChatService _chat
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            await _chat.StopFrameAsync();
            return null;
        }
    }
}
