using Mochi.Protocol.Backend;
using System.IO.Pipes;
using System.Text;

namespace Mochi.Backend.Services
{
    internal sealed class BackendChannelService
    {
        public async Task<BackendChannel> OpenAsync(CancellationToken cancellationToken)
        {
            var inputHandle = Environment.GetEnvironmentVariable(
                BackendProtocol.InputHandleEnvironmentVariable);
            var outputHandle = Environment.GetEnvironmentVariable(
                BackendProtocol.OutputHandleEnvironmentVariable);
            if (!string.IsNullOrEmpty(inputHandle) ||
                !string.IsNullOrEmpty(outputHandle))
            {
                if (string.IsNullOrEmpty(inputHandle) ||
                    string.IsNullOrEmpty(outputHandle))
                {
                    throw new InvalidOperationException(
                        "Both anonymous pipe handles must be set.");
                }

                var input = new AnonymousPipeClientStream(PipeDirection.In, inputHandle);
                var output = new AnonymousPipeClientStream(PipeDirection.Out, outputHandle);
                var anonymousReader = new StreamReader(input, Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false, bufferSize: 4096,
                    leaveOpen: true);
                var anonymousWriter = new StreamWriter(output,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    bufferSize: 4096, leaveOpen: true)
                {
                    AutoFlush = true
                };
                return new BackendChannel(anonymousReader, anonymousWriter, input, output);
            }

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
        params IDisposable[] resources) : IAsyncDisposable
    {
        public TextReader Reader { get; } = reader;
        public TextWriter Writer { get; } = writer;

        public ValueTask DisposeAsync()
        {
            if (resources.Length == 0)
            {
                return ValueTask.CompletedTask;
            }
            Reader.Dispose();
            Writer.Dispose();
            foreach (var resource in resources)
            {
                resource.Dispose();
            }
            return ValueTask.CompletedTask;
        }
    }
}
