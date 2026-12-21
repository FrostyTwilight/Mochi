using Mochi.Backend.Services.Scoped.Sessions;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record GetMessageByIdArgs(long MessageId);

    [Command("GetMessageById")]
    internal class GetMessageByIdCommand(
        SessionMessageManagerService _message
        ) : CommandBase<GetMessageByIdArgs>
    {
        public override async Task<object?> Execute(GetMessageByIdArgs args, TextWriter err, CancellationToken cancellationToken)
        {
            return await _message.GetMessageByIdAsync(args.MessageId);
        }
    }
}
