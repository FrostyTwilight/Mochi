using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using System;
using System.Buffers.Text;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text;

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

            List<string> commandBuffer = [];
            while (true)
            {
                stoppingToken.ThrowIfCancellationRequested();

                var line = await reader.ReadLineAsync(stoppingToken);

                stoppingToken.ThrowIfCancellationRequested();

                if (line == null)
                {
                    _lifetime.StopApplication();
                    return;
                }
                if (string.IsNullOrEmpty(line))
                {
                    await _commandExecutor.Execute([.. commandBuffer], writer, err, stoppingToken);
                    commandBuffer.Clear();
                    continue;
                }
                if (line.StartsWith("base64:"))
                {
                    line = Encoding.UTF8.GetString(Base64.DecodeFromChars(line.AsSpan()["base64:".Length..]));
                }
                commandBuffer.Add(line);
            }
        }
    }
}
