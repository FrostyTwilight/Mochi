using Mochi.Protocol.Backend;
using System.IO.Pipes;
using System.Text;

namespace Mochi.Backend.Services
{
    internal sealed class BackendChannelService
    {
        public async Task<BackendChannel> OpenAsync(CancellationToken cancellationToken)
        {
            var pipeName = Environment.GetEnvironmentVariable(
                BackendProtocol.PipeEnvironmentVariable);
            if (string.IsNullOrEmpty(pipeName))
            {
                return new BackendChannel(Console.In, Console.Out);
            }

            var pipe = new NamedPipeClientStream(
                ".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(cancellationToken);
            var reader = new StreamReader(pipe, Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false, bufferSize: 4096,
                leaveOpen: true);
            var writer = new StreamWriter(pipe,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 4096, leaveOpen: true)
            {
                AutoFlush = true
            };
            return new BackendChannel(reader, writer, pipe);
        }
    }

    internal sealed class BackendChannel(
        TextReader reader,
        TextWriter writer,
        NamedPipeClientStream? pipe = null) : IAsyncDisposable
    {
        public TextReader Reader { get; } = reader;
        public TextWriter Writer { get; } = writer;

        public async ValueTask DisposeAsync()
        {
            if (pipe is null)
            {
                return;
            }
            Reader.Dispose();
            Writer.Dispose();
            await pipe.DisposeAsync();
        }
    }
}
