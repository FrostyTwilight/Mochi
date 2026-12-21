using Microsoft.Extensions.Hosting;
using System;
using System.Collections.Generic;
using System.Text;

namespace Mochi.Backend.Commands
{
    [Command("Exit")]
    internal class ExitCommand(
        IHostApplicationLifetime _lifetime
        ) : NoArgumentCommand
    {
        public override Task<object?> Execute(TextWriter err, CancellationToken cancellationToken)
        {
            _lifetime.StopApplication();
            return Task.FromResult<object?>(null);
        }
    }
}
