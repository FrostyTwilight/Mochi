using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("StopFrame")]
    internal class StopFrameCommand(
        ChatFrameService _frames
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            await _frames.StopFrameAsync();
            return null;
        }
    }
}
