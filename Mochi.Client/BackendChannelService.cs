using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

namespace Mochi.Client
{
    internal sealed class BackendChannelService
    {
        private const int PipeBufferSize = 64 * 1024;

        private readonly string? _pipeName;
        private readonly SemaphoreSlim _sendGate = new(1, 1);
        private readonly Channel<GlobalEvent> _events = Channel.CreateUnbounded<GlobalEvent>(
            new UnboundedChannelOptions
            {
                SingleWriter = true,
                AllowSynchronousContinuations = false
            });
        private NamedPipeServerStream? _pipe;
        private AnonymousPipeServerStream? _anonymousInput;
        private AnonymousPipeServerStream? _anonymousOutput;
        private TextReader? _reader;
        private TextWriter? _writer;
        private TaskCompletionSource<BackendResponse<JsonElement>>? _pendingResponse;
        private volatile Exception? _readerError;
        private Task _readerTask = Task.CompletedTask;

        public BackendChannelService(string? pipeName)
        {
            _pipeName = pipeName;
        }

        public ChannelReader<GlobalEvent> Events => _events.Reader;
        public Task Completion => _readerTask;

        public void Configure(ProcessStartInfo startInfo)
        {
            if (_pipeName is not null)
            {
                _pipe = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
                    PipeBufferSize, PipeBufferSize);
                startInfo.Environment[BackendProtocol.PipeEnvironmentVariable] = _pipeName;
                startInfo.Environment.Remove(BackendProtocol.InputHandleEnvironmentVariable);
                startInfo.Environment.Remove(BackendProtocol.OutputHandleEnvironmentVariable);
                startInfo.RedirectStandardInput = false;
                startInfo.RedirectStandardOutput = false;
                return;
            }

            _anonymousInput = new AnonymousPipeServerStream(
                PipeDirection.Out, HandleInheritability.Inheritable, PipeBufferSize);
            _anonymousOutput = new AnonymousPipeServerStream(
                PipeDirection.In, HandleInheritability.Inheritable, PipeBufferSize);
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
                    detectEncodingFromByteOrderMarks: false, bufferSize: PipeBufferSize,
                    leaveOpen: true);
                _writer = new StreamWriter(input,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    bufferSize: PipeBufferSize, leaveOpen: true)
                {
                    AutoFlush = true
                };
                _readerTask = ReadLoopAsync();
                return;
            }

            await WaitForPipeConnectionAsync(process, cancellationToken);
            _reader = new StreamReader(_pipe, Encoding.UTF8,
                detectEncodingFromByteOrderMarks: false, bufferSize: PipeBufferSize,
                leaveOpen: true);
            _writer = new StreamWriter(_pipe,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                bufferSize: PipeBufferSize, leaveOpen: true)
            {
                AutoFlush = true
            };
            _readerTask = ReadLoopAsync();
        }

        public async Task<T> SendAsync<T>(string command, string[] args,
            CancellationToken cancellationToken)
        {
            await _sendGate.WaitAsync(cancellationToken);
            try
            {
                if (_readerError is not null)
                {
                    throw new InvalidOperationException(
                        "The backend connection failed.", _readerError);
                }

                var pending = new TaskCompletionSource<BackendResponse<JsonElement>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                if (Interlocked.CompareExchange(ref _pendingResponse, pending, null) is not null)
                {
                    throw new InvalidOperationException(
                        "A backend command is already waiting for a response.");
                }

                try
                {
                    await _writer!.WriteAsync(
                        BackendProtocol.CreateCommand(command, args).AsMemory(),
                        cancellationToken);
                    await _writer.FlushAsync(cancellationToken);

                    var response = await pending.Task.WaitAsync(cancellationToken);
                    if (response.Ok != 1)
                    {
                        var error = response.Error
                            ?? throw new InvalidOperationException(
                                "The backend command failed without error details.");
                        throw new BackendCommandException(error);
                    }
                    return response.Result.Deserialize<T>()!;
                }
                finally
                {
                    Interlocked.CompareExchange(ref _pendingResponse, null, pending);
                }
            }
            finally
            {
                _sendGate.Release();
            }
        }

        private async Task ReadLoopAsync()
        {
            Exception? failure = null;
            try
            {
                while (true)
                {
                    var json = await BackendProtocol.ReadMessageJsonAsync(
                        _reader!, CancellationToken.None);
                    if (json is null)
                    {
                        break;
                    }

                    using var document = JsonDocument.Parse(json);
                    var root = document.RootElement;
                    var type = root.GetProperty("type").GetString();
                    if (type == BackendMessageTypes.Event)
                    {
                        var ev = root.GetProperty("event").Deserialize<GlobalEvent>()
                            ?? throw new InvalidOperationException(
                                "The backend event payload was empty.");
                        _events.Writer.TryWrite(ev);
                    }
                    else if (type == BackendMessageTypes.Result)
                    {
                        var response =
                            root.Deserialize<BackendResponse<JsonElement>>()!;
                        var pending = Interlocked.Exchange(ref _pendingResponse, null)
                            ?? throw new InvalidOperationException(
                                "The backend sent a result with no pending command.");
                        pending.TrySetResult(response);
                    }
                    else
                    {
                        throw new InvalidOperationException(
                            $"Unknown backend message type '{type}'.");
                    }
                }
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                _readerError = failure;
                var pending = Interlocked.Exchange(ref _pendingResponse, null);
                if (pending is not null)
                {
                    pending.TrySetException(failure ?? new EndOfStreamException(
                        "The backend exited before sending a complete response."));
                }
                _events.Writer.TryComplete(failure);
            }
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
            _events.Writer.TryComplete();
            _sendGate.Dispose();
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
