using Microsoft.Extensions.Hosting;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Services
{
    internal class MochiWorker(
        IHostApplicationLifetime _lifetime,
        CommandExecutorService _commandExecutor,
        BackendChannelService _channels,
        BackendOutputService _output
        ) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await using var channel = await _channels.OpenAsync(stoppingToken);
            _output.Attach(channel.Writer);
            try
            {
                await RunAsync(channel.Reader, stoppingToken);
            }
            finally
            {
                _output.Detach();
            }
        }

        private async Task RunAsync(TextReader reader, CancellationToken stoppingToken)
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
                await _commandExecutor.Execute(command, err, stoppingToken);
            }
        }
    }
}
