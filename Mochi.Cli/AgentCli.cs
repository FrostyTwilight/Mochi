using Microsoft.Extensions.DependencyInjection;
using Mochi.Client;
using Mochi.Client.Agents;
using Mochi.Client.Sessions;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Cli
{
    internal sealed class AgentCli
    {
        private readonly CliOptions _options;
        private readonly IAgentRunner _runner;
        private readonly ISessionRuntime _runtime;
        private readonly BackendProfile _backendProfile;
        private readonly HashSet<string> _allowedTools;
        private string _thinking;
        private string? _sessionId;
        private CancellationTokenSource? _activeRun;

        private AgentCli(CliOptions options, IAgentRunner runner,
            ISessionRuntime runtime, BackendProfile backendProfile)
        {
            _options = options;
            _runner = runner;
            _runtime = runtime;
            _backendProfile = backendProfile;
            _allowedTools = new(options.Tools, StringComparer.Ordinal);
            _thinking = options.Thinking;
            _sessionId = options.SessionId;
        }

        public static async Task<int> RunAsync(string[] args)
        {
            var options = CliOptions.Parse(args);
            if (options.ShowHelp)
            {
                PrintHelp();
                return 0;
            }

            var config = await ReadConfigAsync(
                options.SnapshotPath, CancellationToken.None);
            var backendProfile = new BackendProfile
            {
                BackendExecutablePath = options.BackendExecutablePath,
                WorkingDirectory = options.WorkingDirectory,
                SnapshotPath = options.SnapshotPath,
                Config = config
            };
            var services = new ServiceCollection();
            services.AddMochiClientSessions(options =>
                options.DefaultProfile = backendProfile);
            services.AddMochiClientAgents();
            await using var provider = services.BuildServiceProvider();

            var cli = new AgentCli(
                options,
                provider.GetRequiredService<IAgentRunner>(),
                provider.GetRequiredService<ISessionRuntime>(),
                backendProfile);
            return await cli.RunAsync();
        }

        internal static void WriteError(Exception exception)
        {
            Console.Error.WriteLine($"error: {exception.Message}");
            var stackTrace = exception is BackendCommandException backendError
                ? backendError.Error.StackTrace
                : exception.StackTrace;
            if (!string.IsNullOrWhiteSpace(stackTrace) &&
                !exception.Message.Contains(stackTrace, StringComparison.Ordinal))
            {
                Console.Error.WriteLine(stackTrace);
            }
        }

        private async Task<int> RunAsync()
        {
            ConsoleCancelEventHandler cancelHandler = OnCancelKeyPress;
            Console.CancelKeyPress += cancelHandler;
            try
            {
                if (_options.Prompt is not null)
                {
                    var result = await RunPromptAsync(_options.Prompt);
                    return result.Outcome == AgentRunOutcome.Completed ? 0 : 1;
                }
                return await RunInteractiveAsync();
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }

        private async Task<AgentRunResult> RunPromptAsync(string prompt)
        {
            var isNewSession = _sessionId is null;
            var observer = new CliAgentObserver();
            using var cancellation = new CancellationTokenSource();
            Volatile.Write(ref _activeRun, cancellation);
            AgentRunResult result;
            try
            {
                result = await _runner.RunAsync(new AgentRunRequest
                {
                    SessionId = _sessionId,
                    Prompt = prompt,
                    Profile = new AgentProfile
                    {
                        AllowedTools = [.. _allowedTools],
                        Thinking = _thinking,
                        MaxSteps = _options.MaxSteps
                    },
                    ToolPolicy = RunAllowedToolsPolicy.Instance,
                    Observer = observer,
                    OnChunk = observer.OnChunkAsync
                }, cancellationToken: cancellation.Token);
            }
            finally
            {
                Volatile.Write(ref _activeRun, null);
            }
            _sessionId = result.SessionId;

            if (isNewSession)
            {
                Console.Error.WriteLine($"session: {result.SessionId}");
            }
            if (result.Outcome == AgentRunOutcome.Completed)
            {
                if (!observer.WroteText && result.Text is not null)
                {
                    Console.WriteLine(result.Text);
                }
            }
            else if (result.Outcome == AgentRunOutcome.MaxStepsReached)
            {
                Console.Error.WriteLine(
                    $"stopped after {result.Steps} model frames.");
            }
            else if (result.Outcome == AgentRunOutcome.Cancelled)
            {
                Console.Error.WriteLine("run cancelled.");
            }
            else if (result.Outcome == AgentRunOutcome.Paused)
            {
                Console.Error.WriteLine("agent paused between model frames.");
            }
            else if (result.Error is not null)
            {
                WriteError(result.Error);
            }
            return result;
        }

        private void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
        {
            var run = Volatile.Read(ref _activeRun);
            if (run is null)
            {
                return;
            }
            e.Cancel = true;
            run.Cancel();
        }

        private async Task<int> RunInteractiveAsync()
        {
            var interactive = !Console.IsInputRedirected;
            if (interactive)
            {
                Console.WriteLine(
                    "Mochi CLI. Type :help for built-in commands, :quit to exit.");
            }

            while (true)
            {
                if (interactive)
                {
                    Console.Write("> ");
                }

                var line = await Console.In.ReadLineAsync();
                if (line is null)
                {
                    return 0;
                }
                line = line.Trim();
                if (line.Length == 0)
                {
                    continue;
                }

                if (line.StartsWith(':'))
                {
                    try
                    {
                        if (!await ExecuteCommandAsync(line))
                        {
                            return 0;
                        }
                    }
                    catch (Exception ex)
                    {
                        WriteError(ex);
                    }
                    continue;
                }

                try
                {
                    await RunPromptAsync(line);
                }
                catch (Exception ex)
                {
                    WriteError(ex);
                }
            }
        }

        private async Task<bool> ExecuteCommandAsync(string line)
        {
            var parts = line.Split(' ', 2,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var command = parts[0].ToLowerInvariant();
            var argument = parts.Length > 1 ? parts[1] : null;

            switch (command)
            {
                case ":quit":
                case ":exit":
                    return false;
                case ":help":
                    PrintHelp();
                    return true;
                case ":new":
                    if (_sessionId is not null)
                    {
                        await _runtime.StopSessionAsync(_sessionId);
                    }
                    _sessionId = null;
                    Console.WriteLine(
                        "The next prompt will create a new session.");
                    return true;
                case ":session":
                    if (argument is null)
                    {
                        Console.WriteLine(_sessionId ?? "(none)");
                        return true;
                    }
                    _sessionId = Guid.Parse(argument).ToString("N");
                    Console.WriteLine($"session: {_sessionId}");
                    return true;
                case ":sessions":
                    await ListSessionsAsync(argument);
                    return true;
                case ":compact":
                    await CompactAsync();
                    return true;
                case ":fork":
                    await ForkAsync(argument);
                    return true;
                case ":last-message":
                case ":last-message-id":
                case ":last-id":
                case ":last":
                    await ShowLastMessageIdAsync();
                    return true;
                case ":restart":
                    if (_sessionId is null)
                    {
                        Console.WriteLine("No current session.");
                        return true;
                    }
                    await _runtime.StopSessionAsync(_sessionId);
                    Console.WriteLine(
                        "Backend stopped; the next prompt will start a new backend.");
                    return true;
                case ":enable":
                case ":disable":
                    SetTools(command == ":enable", argument);
                    return true;
                case ":tools":
                    await ListToolsAsync();
                    return true;
                case ":thinking":
                    SetThinking(argument);
                    return true;
                case ":system":
                    await InsertMessageAsync(
                        "AddSystemText", "system", argument);
                    return true;
                case ":assistant":
                    await InsertMessageAsync(
                        "AddAssistantText", "assistant", argument);
                    return true;
                default:
                    Console.Error.WriteLine(
                        $"Unknown command '{command}'. Type :help.");
                    return true;
            }
        }

        private void SetTools(bool enabled, string? argument)
        {
            var names = argument?.Split(
                [',', ' ', '\t'],
                StringSplitOptions.RemoveEmptyEntries |
                StringSplitOptions.TrimEntries) ?? [];
            if (names.Length == 0)
            {
                Console.Error.WriteLine(
                    $"Usage: {(enabled ? ":enable" : ":disable")} <tool[,tool...]>");
                return;
            }

            foreach (var name in names)
            {
                if (enabled)
                {
                    _allowedTools.Add(name);
                }
                else
                {
                    _allowedTools.Remove(name);
                }
            }
            Console.WriteLine(
                $"{(enabled ? "Enabled" : "Disabled")}: {string.Join(", ", names)}");
        }

        private async Task ListToolsAsync()
        {
            await using var controller = CreateController();
            await controller.StartAsync();
            var tools = await controller.SendAsync<ToolStatus[]>("GetTools");
            if (tools.Length == 0)
            {
                Console.WriteLine("No tools available.");
                return;
            }
            foreach (var tool in tools)
            {
                var state = _allowedTools.Contains(tool.Name)
                    ? "enabled"
                    : "disabled";
                Console.WriteLine($"{tool.Name} ({state}): {tool.Description}");
            }
        }

        private async Task ListSessionsAsync(string? query)
        {
            await using var driver = await _runtime.OpenColdBackend();
            var sessions = query is null
                ? await driver.SendAsync<SessionMetadata[]>("QuerySessions")
                : await driver.SendAsync<SessionMetadata[]>(
                    "QuerySessions", [query]);
            if (sessions.Length == 0)
            {
                Console.WriteLine(query is null
                    ? "No sessions found."
                    : $"No sessions found matching '{query}'.");
                return;
            }

            foreach (var session in sessions)
            {
                var title = session.SummaryName.Length == 0
                    ? "(untitled)"
                    : session.SummaryName;
                var workspace = session.Workspace.Length == 0
                    ? "(no workspace)"
                    : session.Workspace;
                var createdAt = DateTimeOffset
                    .FromUnixTimeMilliseconds(session.CreatedAt)
                    .ToLocalTime()
                    .ToString("yyyy-MM-dd HH:mm");
                var markers = new List<string>();
                if (session.SessionId == _sessionId)
                {
                    markers.Add("current");
                }
                if (session.IsInvalid)
                {
                    markers.Add("invalid");
                }
                var suffix = markers.Count == 0
                    ? ""
                    : $" [{string.Join(", ", markers)}]";
                Console.WriteLine(
                    $"{session.SessionId}  {createdAt}  {title}  {workspace}{suffix}");
            }
        }

        private async Task ShowLastMessageIdAsync()
        {
            if (_sessionId is null)
            {
                Console.WriteLine("No current session.");
                return;
            }

            await using var driver = await _runtime.OpenSessionAsync(
                _sessionId, _backendProfile);
            var messages = await driver.SendAsync<Message[]>(
                "GetMessages", ["0", "1"]);
            if (messages.Length == 0)
            {
                Console.WriteLine("No messages.");
                return;
            }
            Console.WriteLine(messages[^1].Id);
        }

        private async Task CompactAsync()
        {
            if (_sessionId is null)
            {
                Console.WriteLine("No current session.");
                return;
            }

            await using var driver = await _runtime.OpenSessionAsync(
                _sessionId, _backendProfile);
            var requestId = await driver.SendAsync<string>(
                "CompactAgent", [_thinking]);
            long messageId;
            while (true)
            {
                var ev = await driver.Events.ReadAsync();
                if (ev.Kind == GlobalEvent.EventKind.MessageAppended &&
                    ev.RequestId == requestId &&
                    ev.Message is { Kind: Message.MessageKind.Compact } message)
                {
                    messageId = message.Id;
                    break;
                }
                if (ev.Kind == GlobalEvent.EventKind.AgentCompactFailed &&
                    ev.RequestId == requestId)
                {
                    throw ev.Error is null
                        ? new InvalidOperationException(
                            "The backend reported a compaction failure without details.")
                        : new BackendCommandException(ev.Error);
                }
            }
            Console.WriteLine(
                $"Compacted conversation into message {messageId}.");
        }

        private async Task ForkAsync(string? argument)
        {
            if (_sessionId is null)
            {
                Console.WriteLine("No current session.");
                return;
            }

            long? messageId = null;
            if (argument is not null)
            {
                if (!long.TryParse(argument, out var parsed))
                {
                    Console.Error.WriteLine("Usage: :fork [messageId]");
                    return;
                }
                messageId = parsed;
            }

            await using var driver = await _runtime.OpenSessionAsync(
                _sessionId, _backendProfile);
            var forkedId = messageId is { } id
                ? await driver.SendAsync<string>(
                    "ForkSession", [id.ToString()])
                : await driver.SendAsync<string>("ForkSession");
            _sessionId = forkedId;
            Console.WriteLine($"Forked to session: {forkedId}");
        }

        private BackendController CreateController()
        {
            return new BackendController(new BackendControllerOptions
            {
                BackendExecutablePath = _backendProfile.BackendExecutablePath,
                WorkingDirectory = _backendProfile.WorkingDirectory,
                SnapshotPath = _backendProfile.SnapshotPath,
                ApiKey = _backendProfile.ApiKey
            });
        }

        private void SetThinking(string? argument)
        {
            if (argument is null)
            {
                Console.WriteLine($"thinking: {_thinking}");
                return;
            }
            var level = argument.ToLowerInvariant();
            if (level is not ("low" or "high" or "max" or "none"))
            {
                throw new ArgumentException(
                    $"Unknown thinking level '{argument}'. " +
                    "Expected low, high, max, or none.");
            }
            _thinking = level;
            Console.WriteLine($"thinking: {_thinking}");
        }

        private async Task InsertMessageAsync(string backendCommand,
            string label, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                Console.Error.WriteLine($"Usage: :{label} <text>");
                return;
            }

            SessionDriver driver;
            if (_sessionId is null)
            {
                driver = await _runtime.CreateSessionAsync(_backendProfile);
                _sessionId = driver.SessionId;
                Console.Error.WriteLine($"session: {_sessionId}");
            }
            else
            {
                driver = await _runtime.OpenSessionAsync(
                    _sessionId, _backendProfile);
            }

            await using (driver)
            {
                var id = await driver.SendAsync<long>(
                    backendCommand, [text]);
                Console.WriteLine($"Inserted {label} message {id}.");
            }
        }

        private static async Task<BackendConfig> ReadConfigAsync(string snapshotPath,
            CancellationToken cancellationToken)
        {
            if (!File.Exists(snapshotPath))
            {
                return new BackendConfig();
            }

            var json = await File.ReadAllTextAsync(snapshotPath, cancellationToken);
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("app", out var app))
            {
                return new BackendConfig();
            }
            return app.Deserialize<BackendConfig>(
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new BackendConfig();
        }

        private static void PrintHelp()
        {
            Console.WriteLine("""
                Usage: Mochi.Cli [options] [prompt]

                Options:
                  --backend <path>    Backend apphost (default: matching build under Mochi.Backend/bin)
                  --workdir <dir>     Backend working directory (default: current directory)
                  --snapshot <file>   Backend config snapshot (default: <workdir>/mochi.backend.conf.json)
                  --session <id>      Continue an existing session
                  --tools <names>     Comma-separated tools the agent may run (default: none)
                  --thinking <effort> low, high, max, or none (default: low)
                  --max-steps <n>     Maximum model frames per prompt (default: 32)
                  --                  Treat all following arguments as the prompt

                With a prompt, the CLI runs one agent turn and exits. Without one, every
                input line is sent to the agent as a new prompt in the same session.
                Allowed tools run automatically through the agent loop's tool policy.
                Assistant text streams to stdout; reasoning chunks stream to stderr.

                Built-in commands:
                  :new               Start a new session on the next prompt
                  :session [id]      Show or switch the current session id
                  :sessions [name]   List sessions, optionally filtered by summary name
                  :compact           Summarize the current conversation into a compact message
                  :fork [messageId]  Fork the current session and switch to the new session
                  :last-message      Print the last message id in the current session
                  :restart           Stop the current session's backend
                  :enable <tools>    Enable tools for later prompts
                  :disable <tools>   Disable tools for later prompts
                  :tools             List available tools and their state
                  :thinking [level]  Show or set low, high, max, or none
                  :system <text>     Insert a system message into the current session
                  :assistant <text>  Insert an assistant message into the current session
                  :help              Show this help
                  :quit              Exit the CLI

                Session ids are printed to stderr when a new session is created.
                Use --session <id> to continue a saved session later.
                Press Ctrl+C while a prompt is running to cancel that run.
                """);
        }
    }
}
