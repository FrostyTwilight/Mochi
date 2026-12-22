using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Mochi.Protocol.Backend;

namespace Mochi.Backend.Tests;

internal sealed class BackendProcess : IAsyncDisposable
{
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(15);

    private readonly Process _process;
    private readonly StreamWriter _input;
    private readonly Task<string> _stderr;
    private readonly List<JsonElement> _events = [];
    private bool _closed;

    public static string ExecutablePath
    {
        get
        {
            var testOutput = Path.GetDirectoryName(typeof(BackendProcess).Assembly.Location)!;
            var targetFramework = new DirectoryInfo(testOutput).Name;
            var configuration = new DirectoryInfo(testOutput).Parent!.Name;
            var repositoryRoot = Path.GetFullPath(
                Path.Combine(testOutput, "..", "..", "..", ".."));
            return Path.Combine(repositoryRoot, "Mochi.Backend", "bin",
                configuration, targetFramework, "Mochi.Backend.exe");
        }
    }

    private BackendProcess(Process process)
    {
        _process = process;
        _input = process.StandardInput;
        _stderr = process.StandardError.ReadToEndAsync();
    }

    public static BackendProcess Start(TestWorkspace workspace, string? deepSeekBaseUrl = null,
        IReadOnlyList<ToolConfig>? tools = null)
    {
        var workDirectory = Path.Combine(workspace.Root, "backend-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(workDirectory);
        var appConfig = new Dictionary<string, object?>
        {
            ["data"] = workspace.DataRoot
        };
        if (deepSeekBaseUrl is not null)
        {
            appConfig["base_url"] = deepSeekBaseUrl;
            appConfig["model"] = "deepseek-flash";
        }
        if (tools is not null)
        {
            appConfig["tools"] = tools;
        }
        File.WriteAllText(Path.Combine(workDirectory, "mochi.backend.conf.json"),
            JsonSerializer.Serialize(new
            {
                app = appConfig
            }));

        var startInfo = new ProcessStartInfo(ExecutablePath)
        {
            WorkingDirectory = workDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.Environment[BackendProtocol.ApiKeyEnvironmentVariable] = "sk-test";
        var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Could not start the Mochi backend process.");
        return new BackendProcess(process);
    }

    public async Task<JsonElement> SendAsync(string command, params string[] args)
    {
        ObjectDisposedException.ThrowIf(_closed, this);

        var commandLine = string.Join(' ', [command, .. args]);
        await _input.WriteLineAsync(command);
        foreach (var arg in args)
        {
            await _input.WriteLineAsync(arg);
        }
        await _input.WriteLineAsync();
        await _input.FlushAsync();

        var response = new StringBuilder();
        while (true)
        {
            string? line;
            try
            {
                line = await _process.StandardOutput.ReadLineAsync().WaitAsync(CommandTimeout);
            }
            catch (TimeoutException)
            {
                throw new TimeoutException(
                    $"The backend did not answer '{commandLine}' within {CommandTimeout}.");
            }

            if (line is null)
            {
                throw new InvalidOperationException(
                    $"The backend exited before answering '{commandLine}': {await GetStderrAsync()}");
            }
            if (line.Length == 0)
            {
                if (response.Length == 0)
                {
                    continue;
                }

                using var document = JsonDocument.Parse(response.ToString());
                var message = document.RootElement;
                if (message.GetProperty("type").GetString() ==
                    BackendMessageTypes.Event)
                {
                    _events.Add(message.GetProperty("event").Clone());
                    response.Clear();
                    continue;
                }
                return message.Clone();
            }

            if (response.Length > 0)
            {
                response.AppendLine();
            }
            response.Append(line);
        }
    }

    public async Task<JsonElement[]> DrainEventsAsync()
    {
        await SendAsync("GetBackendStatus");
        var events = _events.ToArray();
        _events.Clear();
        return events;
    }

    public async Task StopAsync(bool kill = false)
    {
        if (_closed)
        {
            return;
        }
        _closed = true;

        try
        {
            _input.Close();
        }
        catch (IOException)
        {
            // The process may already have exited.
        }

        if (!_process.HasExited)
        {
            if (kill)
            {
                _process.Kill(entireProcessTree: true);
            }
            else
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try
                {
                    await _process.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync();
                }
            }
        }

        await _process.WaitForExitAsync();
        await _stderr;
        _process.Dispose();
    }

    private async Task<string> GetStderrAsync()
    {
        if (!_process.HasExited)
        {
            return "(stderr was not collected because the process is still running)";
        }
        return await _stderr;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
    }
}
