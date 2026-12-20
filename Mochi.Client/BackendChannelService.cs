using Mochi.Protocol.Backend;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace Mochi.Client
{
    internal sealed class BackendChannelService
    {
        private readonly string? _pipeName;
        private NamedPipeServerStream? _pipe;
        private AnonymousPipeServerStream? _anonymousInput;
        private AnonymousPipeServerStream? _anonymousOutput;
        private TextReader? _reader;
        private TextWriter? _writer;

        public BackendChannelService(string? pipeName)
        {
            _pipeName = pipeName;
        }

        public void Configure(ProcessStartInfo startInfo)
        {
            if (_pipeName is not null)
            {
                _pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                startInfo.Environment[BackendProtocol.PipeEnvironmentVariable] = _pipeName;
                startInfo.Environment.Remove(BackendProtocol.InputHandleEnvironmentVariable);
                startInfo.Environment.Remove(BackendProtocol.OutputHandleEnvironmentVariable);
                startInfo.RedirectStandardInput = false;
                startInfo.RedirectStandardOutput = false;
                return;
            }

            _anonymousInput = new AnonymousPipeServerStream(
                PipeDirection.Out, HandleInheritability.Inheritable);
            _anonymousOutput = new AnonymousPipeServerStream(
                PipeDirection.In, HandleInheritability.Inheritable);
            startInfo.Environment[BackendProtocol.InputHandleEnvironmentVariable] =
                _anonymousInput.GetClientHandleAsString();
            startInfo.Environment[BackendProtocol.OutputHandleEnvironmentVariable] =
                _anonymousOutput.GetClientHandleAsString();
            startInfo.Environment.Remove(BackendProtocol.PipeEnvironmentVariable);
            startInfo.RedirectStandardInput = false;
            startInfo.RedirectStandardOutput = false;
        }

        public async Task ConnectAsync(Process process, CancellationToken cancellationToken)
        {
            if (_pipe is null)
            {
                var input = _anonymousInput!;
                var output = _anonymousOutput!;
                input.DisposeLocalCopyOfClientHandle();
                output.DisposeLocalCopyOfClientHandle();
                _reader = new StreamReader(output, Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false, bufferSize: 4096,
                    leaveOpen: true);
                _writer = new StreamWriter(input,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    bufferSize: 4096, leaveOpen: true)
                {
                    AutoFlush = true
                };
                return;
            }

            await WaitForPipeConnectionAsync(process, cancellationToken);
            _reader = new StreamReader(_pipe, Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false, bufferSize: 4096,
                leaveOpen: true);
            _writer = new StreamWriter(_pipe,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: 4096, leaveOpen: true)
            {
                AutoFlush = true
            };
        }

        public async Task<T> SendAsync<T>(string command, string[] args,
            CancellationToken cancellationToken)
        {
            await _writer!.WriteAsync(
                BackendProtocol.CreateCommand(command, args).AsMemory(), cancellationToken);
            await _writer.FlushAsync(cancellationToken);
            return await BackendProtocol.ReadResultAsync<T>(_reader!, cancellationToken);
        }

        public void CloseInput()
        {
            if (_pipe is not null)
            {
                _pipe.Dispose();
                _pipe = null;
                _writer = null;
                return;
            }

            try
            {
                _writer?.Dispose();
            }
            catch (IOException)
            {
                // The backend may have exited before its input was closed.
            }
            _writer = null;
            _anonymousInput?.Dispose();
            _anonymousInput = null;
        }

        public void Dispose()
        {
            _writer?.Dispose();
            _reader?.Dispose();
            _pipe?.Dispose();
            _anonymousInput?.Dispose();
            _anonymousOutput?.Dispose();
        }

        private async Task WaitForPipeConnectionAsync(Process process,
            CancellationToken cancellationToken)
        {
            using var connectionSource =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var connectionTask = _pipe!.WaitForConnectionAsync(connectionSource.Token);
            var exitTask = process.WaitForExitAsync(cancellationToken);
            if (await Task.WhenAny(connectionTask, exitTask) == connectionTask)
            {
                await connectionTask;
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            connectionSource.Cancel();
            try
            {
                await connectionTask;
            }
            catch (OperationCanceledException)
            {
            }
            throw new InvalidOperationException(
                "The backend exited before connecting to the named pipe.");
        }
    }
}
