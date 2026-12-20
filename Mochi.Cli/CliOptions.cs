namespace Mochi.Cli
{
    internal sealed class CliOptions
    {
        public string BackendExecutablePath { get; init; } = "";
        public string WorkingDirectory { get; init; } = "";
        public string SnapshotPath { get; init; } = "";
        public string? PipeName { get; init; }
        public string? CommandLine { get; init; }
        public bool ShowHelp { get; init; }

        public static CliOptions Parse(string[] args)
        {
            string? backendPath = null;
            string? workingDirectory = null;
            string? snapshotPath = null;
            string? pipeName = null;
            var commandParts = new List<string>();
            var optionsEnded = false;

            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                if (optionsEnded)
                {
                    commandParts.Add(arg);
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
                    case "--pipe":
                        pipeName = ReadValue(args, ref i, arg);
                        break;
                    default:
                        optionsEnded = true;
                        commandParts.Add(arg);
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

            return new CliOptions
            {
                BackendExecutablePath = resolvedBackendPath,
                WorkingDirectory = resolvedWorkingDirectory,
                SnapshotPath = resolvedSnapshotPath,
                PipeName = pipeName,
                CommandLine = commandParts.Count == 0
                    ? null
                    : commandParts.Count == 1
                        ? commandParts[0]
                        : string.Join(' ', commandParts.Select(QuoteArgument))
            };
        }

        private static string QuoteArgument(string value)
        {
            return "'" + value.Replace("'", "'\\''") + "'";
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
