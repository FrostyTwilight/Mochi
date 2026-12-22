using Mochi.Backend.Abstractions;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mochi.Backend.Services.Tools.Builtins
{
    internal class ShellTool : ToolBase<ShellTool.Arguments>
    {
        public sealed record Arguments(string Command, string? Stdin = null);

        public override ToolDefinition Definition { get; } = new(
            "shell",
            "Runs a PowerShell 7 command in the session workspace.",
            JsonNode.Parse(
                """
                {
                  "type": "object",
                  "properties": {
                    "command": {
                      "type": "string",
                      "description": "The PowerShell 7 command to run."
                    },
                    "stdin": {
                      "type": "string",
                      "description": "Text written to standard input before it is closed."
                    }
                  },
                  "required": ["command"],
                  "additionalProperties": false
                }
                """)!.AsObject(),
            Read: true, Write: true, Danger: true, Shell: true);

        public override async Task<string> ExecuteAsync(Arguments arguments,
            ToolContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var workspace = WorkspacePath.GetRoot(
                context.Workspace, context.FileSystem);
            var startInfo = new ProcessStartInfo
            {
                FileName = FindPwsh(),
                WorkingDirectory = workspace,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (var argument in new[]
                { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command" })
            {
                startInfo.ArgumentList.Add(argument);
            }
            startInfo.ArgumentList.Add(arguments.Command);

            using var process = new Process { StartInfo = startInfo };
            var eventId = context.ToolCallId.Length == 0
                ? Guid.NewGuid().ToString("N")
                : context.ToolCallId;
            var started = false;
            var cancelled = false;
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            Task stdoutPump = Task.CompletedTask;
            Task stderrPump = Task.CompletedTask;
            try
            {
                process.Start();
                started = true;
                context.CustomEventEmitter.Emit("shell_started", eventId,
                    JsonSerializer.Serialize(new
                    {
                        command = arguments.Command,
                        pid = process.Id
                    }));
                stdoutPump = PumpAsync(process.StandardOutput, stdout,
                    "shell_stdout", context.CustomEventEmitter, eventId);
                stderrPump = PumpAsync(process.StandardError, stderr,
                    "shell_stderr", context.CustomEventEmitter, eventId);
                try
                {
                    if (arguments.Stdin is { } stdin)
                    {
                        await process.StandardInput.WriteAsync(
                            stdin.AsMemory(), cancellationToken);
                    }
                    process.StandardInput.Close();
                }
                catch (IOException)
                {
                    // The child can exit before reading all of its stdin.
                }
                await process.WaitForExitAsync(cancellationToken);
                await Task.WhenAll(stdoutPump, stderrPump);
                var output = FormatOutput(stdout.ToString(), stderr.ToString());
                if (process.ExitCode != 0)
                {
                    var message = $"pwsh exited with code {process.ExitCode}.";
                    throw new InvalidOperationException(
                        output.Length == 0
                            ? message
                            : message + Environment.NewLine + output);
                }
                return output;
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                throw;
            }
            finally
            {
                if (started)
                {
                    if (!process.HasExited)
                    {
                        try
                        {
                            process.Kill(entireProcessTree: true);
                        }
                        catch (InvalidOperationException) when (process.HasExited)
                        {
                        }
                        await process.WaitForExitAsync(CancellationToken.None);
                    }
                    await Task.WhenAll(stdoutPump, stderrPump);
                    context.CustomEventEmitter.Emit("shell_stopped", eventId,
                        JsonSerializer.Serialize(new
                        {
                            exitCode = process.HasExited
                                ? process.ExitCode
                                : (int?)null,
                            cancelled
                        }));
                }
            }
        }

        private static async Task PumpAsync(StreamReader reader,
            StringBuilder buffer, string eventType,
            ICustomEventEmitter events, string eventId)
        {
            var characters = new char[4096];
            while (true)
            {
                var count = await reader.ReadAsync(characters.AsMemory());
                if (count == 0)
                {
                    return;
                }
                var text = new string(characters, 0, count);
                buffer.Append(text);
                events.Emit(eventType, eventId, text);
            }
        }

        private static string FormatOutput(string stdout, string stderr)
        {
            if (stderr.Length == 0)
            {
                return stdout;
            }
            var separator = stdout.Length == 0 ||
                stdout.EndsWith('\n') ? "" : Environment.NewLine;
            return stdout + separator + "[stderr]" + Environment.NewLine + stderr;
        }

        private static string FindPwsh()
        {
            var path = Environment.GetEnvironmentVariable("PATH");
            if (!string.IsNullOrEmpty(path))
            {
                foreach (var entry in path.Split(
                    Path.PathSeparator,
                    StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var directory = Environment.ExpandEnvironmentVariables(
                        entry.Trim('"'));
                    if (directory.Length == 0)
                    {
                        continue;
                    }
                    var candidate = Path.Combine(directory, "pwsh.exe");
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            var programFiles = Environment.GetFolderPath(
                Environment.SpecialFolder.ProgramFiles);
            var defaultInstall = Path.Combine(
                programFiles, "PowerShell", "7", "pwsh.exe");
            if (File.Exists(defaultInstall))
            {
                return defaultInstall;
            }
            throw new FileNotFoundException(
                "PowerShell 7 (pwsh.exe) was not found on PATH or in the " +
                "default installation directory.");
        }
    }
}
