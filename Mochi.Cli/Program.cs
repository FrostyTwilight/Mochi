using Mochi.Cli;
using Mochi.Client;
using Mochi.Protocol.Backend;
using System.Text;
using System.Text.Json;

var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
var outputLock = new object();
const string AutoRestartStoppedNotice =
    "Backend keeps exiting without any command; automatic restart stopped. Send a command or use :restart.";
CliOptions options = null!;
BackendController? controller = null;

try
{
    options = CliOptions.Parse(args);
    if (options.ShowHelp)
    {
        PrintHelp();
        return 0;
    }

    await StartNewControllerAsync(CancellationToken.None);
    var policy = new BackendRestartPolicy();

    if (options.CommandLine is not null)
    {
        await ExecuteLineAsync(options.CommandLine, policy, false);
        return 0;
    }

    return await RunInteractiveAsync(policy);
}
catch (Exception ex)
{
    WriteError(ex);
    return 1;
}
finally
{
    if (controller is not null)
    {
        await controller.DisposeAsync();
    }
}

async Task<BackendStatus> StartNewControllerAsync(CancellationToken cancellationToken)
{
    var previous = controller;
    controller = null;
    if (previous is not null)
    {
        Console.Error.WriteLine("Restarting backend...");
        await previous.DisposeAsync();
    }

    controller = new BackendController(new BackendControllerOptions
    {
        BackendExecutablePath = options.BackendExecutablePath,
        WorkingDirectory = options.WorkingDirectory,
        SnapshotPath = options.SnapshotPath,
        PipeName = options.PipeName
    });
    var status = await controller.StartAsync(cancellationToken);
    _ = PrintEventsAsync(controller);
    return status;
}

async Task<bool> ExecuteLineAsync(string line,
    BackendRestartPolicy policy, bool restartAfterExit)
{
    var tokens = BashCommandLine.Parse(line);
    if (tokens.Length == 0)
    {
        return true;
    }
    policy.RecordUserCommand();

    switch (tokens[0])
    {
        case ":quit":
        case ":exit":
            return false;
        case ":help":
            PrintHelp();
            return true;
        case ":restart":
            WriteJson(await StartNewControllerAsync(CancellationToken.None));
            return true;
        default:
            if (controller is null || !controller.IsRunning)
            {
                await StartNewControllerAsync(CancellationToken.None);
            }
            WriteJson(await controller!.SendAsync<object?>(tokens[0], tokens[1..]));
            if (restartAfterExit &&
                tokens[0].Equals("Exit", StringComparison.OrdinalIgnoreCase))
            {
                await RestartAfterUserExitAsync(policy);
            }
            return true;
    }
}

async Task<int> RunInteractiveAsync(BackendRestartPolicy policy)
{
    var interactive = !Console.IsInputRedirected;
    if (interactive)
    {
        Console.WriteLine("Mochi CLI. Type :help for built-in commands, :quit to exit.");
    }

    var exitHandled = false;
    Task<string?>? readTask = null;
    while (true)
    {
        if (controller?.IsRunning == true)
        {
            exitHandled = false;
        }
        else if (!exitHandled)
        {
            exitHandled = true;
            if (policy.DecideRestart(DateTime.UtcNow))
            {
                try
                {
                    await StartNewControllerAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    WriteError(ex);
                    exitHandled = false;
                }
            }
            else
            {
                Console.Error.WriteLine(interactive
                    ? "\n" + AutoRestartStoppedNotice
                    : AutoRestartStoppedNotice);
            }
        }

        readTask ??= ReadLogicalLineAsync(interactive);
        var delayTask = Task.Delay(BackendRestartPolicy.PollInterval);
        if (await Task.WhenAny(readTask, delayTask) != readTask)
        {
            continue;
        }

        var line = await readTask;
        readTask = null;
        if (line is null)
        {
            return 0;
        }
        if (string.IsNullOrWhiteSpace(line))
        {
            continue;
        }
        exitHandled = false;

        try
        {
            if (!await ExecuteLineAsync(line, policy, true))
            {
                return 0;
            }
        }
        catch (BackendCommandException ex)
        {
            WriteError(ex);
        }
        catch (Exception ex)
        {
            WriteError(ex);
        }
    }
}

async Task RestartAfterUserExitAsync(BackendRestartPolicy policy)
{
    if (!policy.DecideRestart(DateTime.UtcNow))
    {
        Console.Error.WriteLine(AutoRestartStoppedNotice);
        return;
    }

    try
    {
        await StartNewControllerAsync(CancellationToken.None);
    }
    catch (Exception ex)
    {
        WriteError(ex);
    }
}

async Task<string?> ReadLogicalLineAsync(bool interactive)
{
    var builder = new StringBuilder();
    while (true)
    {
        if (interactive)
        {
            Console.Write(builder.Length == 0 ? "> " : "... ");
        }

        var line = await Console.In.ReadLineAsync();
        if (line is null)
        {
            return builder.Length == 0 ? null : builder.ToString();
        }

        if (builder.Length > 0)
        {
            builder.Append('\n');
        }
        builder.Append(line);

        try
        {
            BashCommandLine.Parse(builder.ToString());
            return builder.ToString();
        }
        catch (FormatException)
        {
            // Unclosed quotes and a trailing backslash continue on the next line.
        }
    }
}

void WriteJson(object? value)
{
    lock (outputLock)
    {
        Console.WriteLine(JsonSerializer.Serialize(value, jsonOptions));
    }
}

async Task PrintEventsAsync(BackendController backend)
{
    try
    {
        await foreach (var ev in backend.GlobalEvents.ReadAllAsync())
        {
            WriteJson(new BackendEventMessage { Event = ev });
        }
    }
    catch (Exception ex)
    {
        lock (outputLock)
        {
            WriteError(ex, "event stream error");
        }
    }
}

void WriteError(Exception exception, string prefix = "error")
{
    Console.Error.WriteLine($"{prefix}: {exception.Message}");
    var stackTrace = exception is BackendCommandException backendError
        ? backendError.Error.StackTrace
        : exception.StackTrace;
    if (!string.IsNullOrWhiteSpace(stackTrace) &&
        !exception.Message.Contains(stackTrace, StringComparison.Ordinal))
    {
        Console.Error.WriteLine(stackTrace);
    }
}

static void PrintHelp()
{
    Console.WriteLine("""
        Usage: Mochi.Cli [options] [command line]

        Options:
          --backend <path>   Backend apphost (default: matching build under Mochi.Backend/bin)
          --workdir <dir>    Backend working directory (default: current directory)
          --snapshot <file>  Backend config snapshot (default: <workdir>/mochi.backend.conf.json)
          --pipe <name>      Use this named pipe instead of anonymous pipes
          --                 Treat all following arguments as the command line

        With a command line, the CLI starts the backend, runs that command, prints the
        result, and stops. Without one, it reads commands from stdin; unclosed quotes
        and a trailing backslash continue on the next line.
        Backend commands are case-insensitive. Arguments use shell-style quoting:

          QuerySessions garden notes
          AddUserText "hello world"
          SetMetadata '{"SessionId":"...","SummaryName":"...","Workspace":"...","CreatedAt":1}'

        Built-in commands:
          :restart   Restart the backend with the current config snapshot
          :help      Show this help
          :quit      Exit the CLI

        The interactive CLI restarts an exited backend automatically. If it exits
        3 times within 10 seconds without a user command, auto-restart pauses;
        send a command or use :restart to recover.
        Use the backend command GetCommands to list all available backend commands.
        The parser supports single/double quotes, backslash escapes, and # comments at
        the start of a word. It does not expand variables, globs, or command substitutions.
        """);
}
