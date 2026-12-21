namespace Mochi.Cli
{
    internal sealed class CliOptions
    {
        public string BackendExecutablePath { get; init; } = "";
        public string WorkingDirectory { get; init; } = "";
        public string SnapshotPath { get; init; } = "";
        public string? SessionId { get; init; }
        public string[] Tools { get; init; } = [];
        public string Thinking { get; init; } = "low";
        public int MaxSteps { get; init; } = 32;
        public string? Prompt { get; init; }
        public bool ShowHelp { get; init; }

        public static CliOptions Parse(string[] args)
        {
            string? backendPath = null;
            string? workingDirectory = null;
            string? snapshotPath = null;
            string? sessionId = null;
            string? tools = null;
            string? thinking = null;
            int? maxSteps = null;
            var promptParts = new List<string>();
            var optionsEnded = false;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (optionsEnded)
                {
                    promptParts.Add(arg);
                    continue;
                }

                switch (arg)
                {
                    case "-h":
                    case "--help":
                        return new CliOptions { ShowHelp = true };
                    case "--":
                        optionsEnded = true;
                        break;
                    case "--backend":
                        backendPath = ReadValue(args, ref i, arg);
                        break;
                    case "--workdir":
                        workingDirectory = ReadValue(args, ref i, arg);
                        break;
                    case "--snapshot":
                        snapshotPath = ReadValue(args, ref i, arg);
                        break;
                    case "--session":
                        sessionId = ReadValue(args, ref i, arg);
                        break;
                    case "--tools":
                        tools = ReadValue(args, ref i, arg);
                        break;
                    case "--thinking":
                        thinking = ReadValue(args, ref i, arg);
                        break;
                    case "--max-steps":
                        var value = ReadValue(args, ref i, arg);
                        if (!int.TryParse(value, out var parsed) || parsed <= 0)
                        {
                            throw new ArgumentException(
                                "--max-steps requires a positive integer.");
                        }
                        maxSteps = parsed;
                        break;
                    default:
                        optionsEnded = true;
                        promptParts.Add(arg);
                        break;
                }
            }

            var resolvedWorkingDirectory = workingDirectory is null
                ? Environment.CurrentDirectory
                : Path.GetFullPath(workingDirectory);
            var resolvedBackendPath = backendPath is null
                ? FindDefaultBackendPath()
                : Path.GetFullPath(backendPath);
            var resolvedSnapshotPath = snapshotPath is null
                ? Path.Combine(resolvedWorkingDirectory, "mochi.backend.conf.json")
                : Path.GetFullPath(snapshotPath);
            string[] parsedTools = tools is null
                ? []
                : tools.Split(',',
                    StringSplitOptions.RemoveEmptyEntries |
                    StringSplitOptions.TrimEntries);

            return new CliOptions
            {
                BackendExecutablePath = resolvedBackendPath,
                WorkingDirectory = resolvedWorkingDirectory,
                SnapshotPath = resolvedSnapshotPath,
                SessionId = sessionId,
                Tools = parsedTools,
                Thinking = thinking ?? "low",
                MaxSteps = maxSteps ?? 32,
                Prompt = promptParts.Count == 0
                    ? null
                    : string.Join(' ', promptParts)
            };
        }

        private static string ReadValue(string[] args, ref int index, string option)
        {
            if (index + 1 == args.Length)
            {
                throw new ArgumentException($"{option} requires a value.");
            }
            return args[++index];
        }

        private static string FindDefaultBackendPath()
        {
            var outputDirectory = new DirectoryInfo(
                AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar));
            var repositoryRoot = outputDirectory.Parent?.Parent?.Parent?.Parent?.FullName;
            if (repositoryRoot is not null)
            {
                var candidate = Path.Combine(repositoryRoot, "Mochi.Backend", "bin",
                    outputDirectory.Parent?.Name ?? "", outputDirectory.Name,
                    "Mochi.Backend.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            return Path.Combine(Environment.CurrentDirectory, "Mochi.Backend.exe");
        }
    }
}
