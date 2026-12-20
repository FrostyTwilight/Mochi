using Microsoft.Extensions.Hosting;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands
{
    [Command("Exit")]
    internal class ExitCommand(
        IHostApplicationLifetime _lifetime
        ) : CommandBase
    {
        public override async Task<object?> Execute(string[] args, CancellationToken cancellationToken, TextWriter err)
        {
            _lifetime.StopApplication();
            return null;
        }
    }
}
