using Mochi.Backend.Services;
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
            var thinking = ThinkingLevel.Parse(args.Length > 0 ? args[0] : null);
            await _frames.QueueRunFrameAsync(thinking, cancellationToken);
            return null;
        }
    }
}
