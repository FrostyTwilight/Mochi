using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("RunFrame")]
    internal class RunFrameCommand(
        ChatFrameService _frames
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            await _frames.RunFrameAsync(cancellationToken);
            return null;
        }
    }
}
