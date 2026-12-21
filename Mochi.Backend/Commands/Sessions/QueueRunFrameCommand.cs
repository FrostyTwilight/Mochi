using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("QueueRunFrame")]
    internal class QueueRunFrameCommand(
        ChatFrameService _frames
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            await _frames.QueueRunFrameAsync(cancellationToken);
            return null;
        }
    }
}
