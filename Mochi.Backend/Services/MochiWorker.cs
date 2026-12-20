using Microsoft.Extensions.Hosting;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Services
{
    internal class MochiWorker(
        IHostApplicationLifetime _lifetime,
        CommandExecutorService _commandExecutor
        ) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            TextReader reader = Console.In;
            TextWriter writer = Console.Out;
            TextWriter err = Console.Error;

            while (true)
            {
                stoppingToken.ThrowIfCancellationRequested();

                var command = await BackendProtocol.ReadCommandAsync(reader, stoppingToken);
                if (command is null)
                {
                    _lifetime.StopApplication();
                    return;
                }
                await _commandExecutor.Execute(command, writer, err, stoppingToken);
            }
        }
    }
}
