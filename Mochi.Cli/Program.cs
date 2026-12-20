using Mochi.Cli;
using Mochi.Client;
using Mochi.Protocol.Backend;
using System.Text;
using System.Text.Json;

var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
const string AutoRestartStoppedNotice =
    "Backend keeps exiting without any command; automatic restart stopped. Send a command or use :restart.";

try
{
    var options = CliOptions.Parse(args);
    if (options.ShowHelp)
    {
        PrintHelp();
        return 0;
    }

    await using var controller = new BackendController(new BackendControllerOptions
    {
        BackendExecutablePath = options.BackendExecutablePath,
        WorkingDirectory = options.WorkingDirectory,
        SnapshotPath = options.SnapshotPath,
        PipeName = options.PipeName
    });
    await controller.StartAsync();
    var policy = new BackendRestartPolicy();

    if (options.CommandLine is not null)
    {
        await ExecuteLineAsync(controller, options.CommandLine, policy, false);
        return 0;
    }

    return await RunInteractiveAsync(controller, policy);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

async Task<bool> ExecuteLineAsync(BackendController controller, string line,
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
            WriteJson(await controller.RestartAsync());
            return true;
        default:
            if (!controller.IsRunning)
            {
                await controller.RestartAsync();
            }
            WriteJson(await controller.SendAsync<object?>(tokens[0], tokens[1..]));
            if (restartAfterExit &&
                tokens[0].Equals("Exit", StringComparison.OrdinalIgnoreCase))
            {
                await RestartAfterUserExitAsync(controller, policy);
            }
            return true;
    }
}

async Task<int> RunInteractiveAsync(BackendController controller,
    BackendRestartPolicy policy)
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
        if (controller.IsRunning)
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
                    await controller.RestartAsync();
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"error: {ex.Message}");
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
            if (!await ExecuteLineAsync(controller, line, policy, true))
            {
                return 0;
            }
        }
        catch (BackendCommandException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            await RestartAfterUserExitAsync(controller, policy);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
        }
    }
}

async Task RestartAfterUserExitAsync(BackendController controller,
    BackendRestartPolicy policy)
{
    if (!policy.DecideRestart(DateTime.UtcNow))
    {
        Console.Error.WriteLine(AutoRestartStoppedNotice);
        return;
    }

    try
    {
        await controller.RestartAsync();
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"error: {ex.Message}");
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
    Console.WriteLine(JsonSerializer.Serialize(value, jsonOptions));
}

static void PrintHelp()
{
    Console.WriteLine("""
        Usage: Mochi.Cli [options] [command line]

        Options:
          --backend <path>   Backend apphost (default: matching build under Mochi.Backend/bin)
          --workdir <dir>    Backend working directory (default: current directory)
          --snapshot <file>  Backend config snapshot (default: <workdir>/mochi.backend.conf.json)
          --pipe <name>      Use this named pipe instead of stdin/stdout pipes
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
