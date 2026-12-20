using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    [Command("GetMessageById")]
    internal class GetMessageByIdCommand(
        SessionMessageManagerService _message
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            var id = long.Parse(args[0]);
            return await _message.GetMessageByIdAsync(id);
        }
    }
}
