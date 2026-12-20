using Mochi.Cli;
using Mochi.Client;
using System.Text;
using System.Text.Json;

var jsonOptions = new JsonSerializerOptions { WriteIndented = true };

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
        SnapshotPath = options.SnapshotPath
    });
    await controller.StartAsync();

    if (options.CommandLine is not null)
    {
        await ExecuteLineAsync(controller, options.CommandLine);
        return 0;
    }

    return await RunInteractiveAsync(controller);
}
catch (Exception ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

async Task<bool> ExecuteLineAsync(BackendController controller, string line)
{
    var tokens = BashCommandLine.Parse(line);
    if (tokens.Length == 0)
    {
        return true;
    }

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
            WriteJson(await controller.SendAsync<object?>(tokens[0], tokens[1..]));
            return true;
    }
}

async Task<int> RunInteractiveAsync(BackendController controller)
{
    var interactive = !Console.IsInputRedirected;
    if (interactive)
    {
        Console.WriteLine("Mochi CLI. Type :help for built-in commands, :quit to exit.");
    }

    while (true)
    {
        var line = ReadLogicalLine(interactive);
        if (line is null)
        {
            return 0;
        }
        if (string.IsNullOrWhiteSpace(line))
        {
            continue;
        }

        try
        {
            if (!await ExecuteLineAsync(controller, line))
            {
                return 0;
            }
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
        }
    }
}

string? ReadLogicalLine(bool interactive)
{
    var builder = new StringBuilder();
    while (true)
    {
        if (interactive)
        {
            Console.Write(builder.Length == 0 ? "> " : "... ");
        }

        var line = Console.ReadLine();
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

        Use the backend command GetCommands to list all available backend commands.
        The parser supports single/double quotes, backslash escapes, and # comments at
        the start of a word. It does not expand variables, globs, or command substitutions.
        """);
}
