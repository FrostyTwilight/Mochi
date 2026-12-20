using Microsoft.Extensions.Hosting;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Services
{
    internal class MochiWorker(
        IHostApplicationLifetime _lifetime,
        CommandExecutorService _commandExecutor,
        BackendChannelService _channels
        ) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await using var channel = await _channels.OpenAsync(stoppingToken);
            await RunAsync(channel.Reader, channel.Writer, stoppingToken);
        }

        private async Task RunAsync(TextReader reader, TextWriter writer,
            CancellationToken stoppingToken)
        {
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
