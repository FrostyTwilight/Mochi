using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("StopFrame", Hot = true)]
    internal class StopFrameCommand(
        ChatFrameService _frames
        ) : NoArgumentCommand
    {
        public override async Task<object?> Execute(TextWriter err, CancellationToken cancellationToken)
        {
            await _frames.StopFrameAsync();
            return null;
        }
    }
}
