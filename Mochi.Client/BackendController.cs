using Mochi.Protocol.Backend;
using System.Diagnostics;
using System.Text.Json;

namespace Mochi.Client
{
    public sealed class BackendController : IAsyncDisposable
    {
        private static readonly TimeSpan GracefulExitTimeout = TimeSpan.FromSeconds(10);
        private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
        {
            WriteIndented = true
        };

        private readonly string _backendExecutablePath;
        private readonly string _workingDirectory;
        private readonly string _snapshotPath;
        private readonly string? _pipeName;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private Process? _process;
        private Task<string>? _stderrTask;
        private BackendChannelService? _channel;

        public BackendController(BackendControllerOptions options)
        {
            _backendExecutablePath = Path.GetFullPath(options.BackendExecutablePath);
            _workingDirectory = Path.GetFullPath(options.WorkingDirectory);
            _snapshotPath = Path.GetFullPath(options.SnapshotPath);
            _pipeName = string.IsNullOrEmpty(options.PipeName) ? null : options.PipeName;
        }

        public bool IsRunning => _process is { HasExited: false };

        public async Task<BackendStatus> StartAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                return await StartCoreAsync(cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<BackendStatus> RestartAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await StopCoreAsync();
                return await StartCoreAsync(cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task<BackendStatus> ApplySnapshotAsync(MochiConfig snapshot,
            CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await WriteSnapshotAsync(snapshot, cancellationToken);
                await StopCoreAsync();
                return await StartCoreAsync(cancellationToken);
            }
            finally
            {
                _gate.Release();
            }
        }

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                await StopCoreAsync();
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
            await _gate.WaitAsync(cancellationToken);
            try
            {
                return await SendCoreAsync<T>(command, args, cancellationToken);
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

        public async ValueTask DisposeAsync()
        {
            await StopAsync();
        }

        private async Task<BackendStatus> StartCoreAsync(CancellationToken cancellationToken)
        {
            if (IsRunning)
            {
                throw new InvalidOperationException(
                    "The backend is already running. Use RestartAsync instead.");
            }
            if (_process is not null)
            {
                await StopCoreAsync();
            }
            if (!File.Exists(_snapshotPath))
            {
                await WriteSnapshotAsync(new MochiConfig(), cancellationToken);
            }

            var startInfo = new ProcessStartInfo(_backendExecutablePath)
            {
                WorkingDirectory = _workingDirectory,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            startInfo.Environment[BackendProtocol.ConfigEnvironmentVariable] = _snapshotPath;
            var channel = new BackendChannelService(_pipeName);
            channel.Configure(startInfo);
            _channel = channel;

            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Could not start the Mochi backend.");
            _process = process;
            _stderrTask = process.StandardError.ReadToEndAsync();
            await channel.ConnectAsync(process, cancellationToken);
            await SendCoreAsync<bool>("SetHunmanOutput", ["false"], cancellationToken);
            return await SendCoreAsync<BackendStatus>(
                "GetBackendStatus", [], cancellationToken);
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

        private async Task StopCoreAsync()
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
                        using var timeout = new CancellationTokenSource(GracefulExitTimeout);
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
                channel?.Dispose();
                process?.Dispose();
            }
        }

        private async Task WriteSnapshotAsync(MochiConfig snapshot,
            CancellationToken cancellationToken)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_snapshotPath)!);
            var json = JsonSerializer.Serialize(new { app = snapshot }, SnapshotJsonOptions);
            await File.WriteAllTextAsync(_snapshotPath, json, cancellationToken);
        }
    }
}
