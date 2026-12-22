using System.Text.Json;
using Mochi.Client.Sessions;
using Mochi.Frontend.Core;
using Mochi.Protocol.Backend;

namespace Mochi.Frontend.Services;

/// <summary>Resolves the local backend and the DeepSeek profile used by Agent sessions.</summary>
public static class BackendRuntime
{
    public static BackendProfile CreateProfile(WorkbenchSettings settings)
    {
        var apiKey = Environment.GetEnvironmentVariable("MOCHI_BACKEND_API_KEY");
        if (!string.IsNullOrWhiteSpace(settings.ProtectedApiKey))
        {
            apiKey = ApiKeyProtector.Unprotect(settings.ProtectedApiKey);
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "尚未配置 DeepSeek API Key。请在设置中填写，或设置 MOCHI_BACKEND_API_KEY 后重试。");
        }

        var executable = ResolveExecutable();
        var executableDirectory = Path.GetDirectoryName(executable)!;
        var workspace = Path.GetFullPath(WorkbenchWorkspace.Resolve(settings));
        if (!Directory.Exists(workspace))
        {
            throw new DirectoryNotFoundException("工作区文件夹不存在：" + workspace);
        }

        var userBackendDirectory = Path.Combine(MochiPaths.DataDirectory, "backend");
        var dataDirectory = Path.Combine(MochiPaths.DataDirectory, "agent-data");
        Directory.CreateDirectory(userBackendDirectory);
        Directory.CreateDirectory(dataDirectory);
        var (baseUrl, model) = ResolveModelSettings(executableDirectory);
        var workspaceGlob = workspace.Replace('\\', '/').TrimEnd('/') + "/**";
        var blocked = new[] { "**/.env", "**/secrets/**" };

        return new BackendProfile
        {
            BackendExecutablePath = executable,
            WorkingDirectory = workspace,
            SnapshotPath = Path.Combine(userBackendDirectory, "agent-session.conf.json"),
            ApiKey = apiKey,
            Config = new BackendConfig
            {
                DataRoot = dataDirectory,
                DeepSeekEndpointBaseURL = baseUrl,
                DeepSeekModel = model,
                FileSystem = new FileSystemConfig
                {
                    Read = new FileSystemAccessConfig
                    {
                        Whitelist = [workspaceGlob],
                        Blacklist = [.. blocked]
                    },
                    Write = new FileSystemAccessConfig
                    {
                        Whitelist = [workspaceGlob],
                        Blacklist = [.. blocked]
                    }
                }
            }
        };
    }

    private static (string BaseUrl, string Model) ResolveModelSettings(string backendDirectory)
    {
        var baseUrl = Environment.GetEnvironmentVariable("MOCHI_DEEPSEEK_BASE_URL");
        var model = Environment.GetEnvironmentVariable("MOCHI_DEEPSEEK_MODEL");
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
        {
            var configPath = Path.Combine(backendDirectory, "mochi.backend.conf.json");
            if (File.Exists(configPath))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(configPath));
                if (document.RootElement.TryGetProperty("app", out var app))
                {
                    if (string.IsNullOrWhiteSpace(baseUrl) && app.TryGetProperty("base_url", out var baseNode))
                    {
                        baseUrl = baseNode.GetString();
                    }

                    if (string.IsNullOrWhiteSpace(model) && app.TryGetProperty("model", out var modelNode))
                    {
                        model = modelNode.GetString();
                    }
                }
            }
        }

        return (string.IsNullOrWhiteSpace(baseUrl) ? "https://api.deepseek.com" : baseUrl,
            string.IsNullOrWhiteSpace(model) ? "deepseek-flash" : model);
    }

    private static string ResolveExecutable()
    {
        var configured = Environment.GetEnvironmentVariable("MOCHI_BACKEND_EXE");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!File.Exists(configured))
            {
                throw new InvalidOperationException("MOCHI_BACKEND_EXE 指向的文件不存在：" + configured);
            }

            return Path.GetFullPath(configured);
        }

        var executableDirectory = Path.GetDirectoryName(Environment.ProcessPath) ?? "";
        foreach (var startDirectory in new[] { executableDirectory, AppContext.BaseDirectory })
        {
            if (string.IsNullOrEmpty(startDirectory))
            {
                continue;
            }

            var directory = new DirectoryInfo(startDirectory);
            for (var depth = 0; depth < 3 && directory is not null; depth++)
            {
                var candidate = Path.Combine(directory.FullName, "Mochi.Backend.exe");
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }

                directory = directory.Parent;
            }
        }

        if (Directory.Exists(executableDirectory))
        {
            foreach (var dataDirectory in Directory.GetDirectories(executableDirectory, "data_*"))
            {
                var candidate = Path.Combine(dataDirectory, "Mochi.Backend.exe");
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Mochi.slnx")))
        {
            root = root.Parent;
        }

        if (root is not null)
        {
            foreach (var configuration in new[] { "Debug", "Release" })
            {
                var candidate = Path.Combine(root.FullName, "Mochi.Backend", "bin", configuration,
                    "net11.0", "Mochi.Backend.exe");
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException(
            "未找到 Mochi.Backend.exe。请先构建后端，或设置 MOCHI_BACKEND_EXE 指向它。");
    }
}
