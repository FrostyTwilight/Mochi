using Mochi.Backend.Services.Scoped.Sessions;
using Mochi.Protocol.Messages;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands.Sessions.Events
{
    [Command("QueryMessageEvents")]
    internal class QueryMessageEventsCommand(
        SessionMessageManagerService _message
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, TextWriter err, CancellationToken cancellationToken)
        {
            var count = int.Parse(args[0]);
            var list = new List<MessageEvent>();
            for (int i = 0; i < count; i++)
            {
                if(_message.DequeueEvent(out var ev))
                {
                    list.Add(ev);
                }
                else
                {
                    break;
                }
            }
            return list;
        }
    }
}
