using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.Diagnostics;
using System.Threading.Channels;

namespace Mochi.Client
{
    public sealed class BackendController : IAsyncDisposable
    {
        private static readonly TimeSpan GracefulExitTimeout = TimeSpan.FromSeconds(10);

        private readonly string _backendExecutablePath;
        private readonly string _workingDirectory;
        private readonly string _snapshotPath;
        private readonly BackendSnapshotService _snapshotService;
        private readonly string? _pipeName;
        private readonly string? _apiKey;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private Process? _process;
        private Task<string>? _stderrTask;
        private BackendChannelService? _channel;
        private bool _started;
        private bool _disposed;

        public BackendController(BackendControllerOptions options)
        {
            _backendExecutablePath = Path.GetFullPath(options.BackendExecutablePath);
            _workingDirectory = Path.GetFullPath(options.WorkingDirectory);
            _snapshotPath = Path.GetFullPath(options.SnapshotPath);
            _snapshotService = new BackendSnapshotService(_snapshotPath);
            _pipeName = string.IsNullOrEmpty(options.PipeName) ? null : options.PipeName;
            _apiKey = options.ApiKey;
        }

        public bool IsRunning => _process is { HasExited: false };
        public ChannelReader<GlobalEvent> GlobalEvents =>
            _channel?.Events ?? throw new InvalidOperationException(
                "The backend must be started before reading global events.");

        public async Task<BackendStatus> StartAsync(CancellationToken cancellationToken = default)
        {
            await EnterGateAsync(cancellationToken);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_started)
                {
                    throw new InvalidOperationException(
                        "A BackendController can only be started once.");
                }
                _started = true;
                try
                {
                    return await StartCoreAsync(cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    await StopCoreAsync(CancellationToken.None);
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            await EnterGateAsync(cancellationToken);
            try
            {
                await StopCoreAsync(cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task<T> SendAsync<T>(string command,
            CancellationToken cancellationToken = default)
        {
            return SendAsync<T>(command, [], cancellationToken);
        }

        public async Task<T> SendAsync<T>(string command, string[] args,
            CancellationToken cancellationToken = default)
        {
            await EnterGateAsync(cancellationToken);
            try
            {
                try
                {
                    return await SendCoreAsync<T>(
                        command, args, cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    await StopCoreAsync(CancellationToken.None);
                    throw;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        public Task<BackendStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            return SendAsync<BackendStatus>("GetBackendStatus", cancellationToken);
        }

        internal void Kill()
        {
            var process = _process;
            if (process is null)
            {
                return;
            }
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception exception)
                when (exception is InvalidOperationException or ObjectDisposedException)
            {
                // The process exited or was already disposed concurrently.
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _gate.WaitAsync();
            try
            {
                if (_disposed)
                {
                    return;
                }
                _disposed = true;
                await StopCoreAsync(CancellationToken.None);
            }
            finally
            {
                _gate.Release();
            }
        }

        private async Task<BackendStatus> StartCoreAsync(CancellationToken cancellationToken)
        {
            if (!File.Exists(_snapshotPath))
            {
                await _snapshotService.WriteAsync(new BackendConfig(), cancellationToken);
            }

            var startInfo = new ProcessStartInfo(_backendExecutablePath)
            {
                WorkingDirectory = _workingDirectory,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.Environment[BackendProtocol.ConfigEnvironmentVariable] = _snapshotPath;
            if (_apiKey is not null)
            {
                startInfo.Environment[BackendProtocol.ApiKeyEnvironmentVariable] = _apiKey;
            }
            var channel = new BackendChannelService(_pipeName);
            channel.Configure(startInfo);
            _channel = channel;

            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start the Mochi backend.");
            _process = process;
            _stderrTask = process.StandardError.ReadToEndAsync();
            await channel.ConnectAsync(process, cancellationToken);
            return await SendCoreAsync<BackendStatus>(
                "GetBackendStatus", [], cancellationToken);
        }

        private async Task EnterGateAsync(CancellationToken cancellationToken)
        {
            try
            {
                await _gate.WaitAsync(cancellationToken);
                return;
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                await _gate.WaitAsync(CancellationToken.None);
                try
                {
                    await StopCoreAsync(CancellationToken.None);
                }
                finally
                {
                    _gate.Release();
                }
                throw;
            }
        }

        private async Task<T> SendCoreAsync<T>(string command, string[] args,
            CancellationToken cancellationToken)
        {
            var process = _process;
            if (process is null || process.HasExited)
            {
                throw new InvalidOperationException("The backend is not running.");
            }

            return await _channel!.SendAsync<T>(command, args, cancellationToken);
        }

        private async Task StopCoreAsync(CancellationToken cancellationToken = default)
        {
            var channel = _channel;
            var process = _process;
            var stderrTask = _stderrTask;
            _channel = null;
            _process = null;
            _stderrTask = null;
            try
            {
                channel?.CloseInput();

                if (process is not null)
                {
                    if (!process.HasExited)
                    {
                        using var timeout =
                            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        timeout.CancelAfter(GracefulExitTimeout);
                        try
                        {
                            await process.WaitForExitAsync(timeout.Token);
                        }
                        catch (OperationCanceledException)
                        {
                            process.Kill(entireProcessTree: true);
                            await process.WaitForExitAsync();
                        }
                    }

                    await process.WaitForExitAsync();
                    if (stderrTask is not null)
                    {
                        await stderrTask;
                    }
                }
            }
            finally
            {
                if (channel is not null)
                {
                    await channel.Completion;
                    channel.Dispose();
                }
                process?.Dispose();
            }
        }

    }
}
