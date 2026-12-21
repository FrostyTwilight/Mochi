using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("FlushMessageChunk")]
    internal class FlushMessageChunkCommand(
        SessionMessageManagerService _message
        ) : NoArgumentCommand
    {
        public override async Task<object?> Execute(TextWriter err, CancellationToken cancellationToken)
        {
            await _message.FlushMessageChunksAsync();
            return null;
        }
    }
}
