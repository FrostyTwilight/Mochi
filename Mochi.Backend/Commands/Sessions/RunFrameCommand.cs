using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("RunFrame")]
    internal class RunFrameCommand(
        AIChatService _chat
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            await _chat.RunFrameAsync(cancellationToken);
            return null;
        }
    }
}
