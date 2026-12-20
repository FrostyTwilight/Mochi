using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("FlushMessageChunk")]
    internal class FlushMessageChunkCommand(
        SessionMessageManagerService _message
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            await _message.FlushMessageChunksAsync();
            return null;
        }
    }
}
