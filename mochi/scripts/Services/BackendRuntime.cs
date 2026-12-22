using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Godot;
using Mochi.Client.Sessions;
using Mochi.Protocol.Backend;

namespace Mochi.Services;

/// <summary>Resolves the local backend and the DeepSeek profile used by Agent sessions.</summary>
public static class BackendRuntime
{
    public static BackendProfile CreateProfile()
    {
        var apiKey = System.Environment.GetEnvironmentVariable("MOCHI_BACKEND_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "尚未配置 DeepSeek API Key。请设置 MOCHI_BACKEND_API_KEY 后重试。");
        }

        var executable = ResolveExecutable();
        var executableDirectory = Path.GetDirectoryName(executable)!;
        var documents = OS.GetSystemDir(OS.SystemDir.Documents);
        var userBackendDirectory = Path.Combine(ProjectSettings.GlobalizePath("user://"), "backend");
        var dataDirectory = Path.Combine(ProjectSettings.GlobalizePath("user://"), "agent-data");
        Directory.CreateDirectory(userBackendDirectory);
        Directory.CreateDirectory(dataDirectory);
        var (baseUrl, model) = ResolveModelSettings(executableDirectory);
        var documentsGlob = documents.Replace('\\', '/').TrimEnd('/') + "/**";

        return new BackendProfile
        {
            BackendExecutablePath = executable,
            WorkingDirectory = documents,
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
                        Whitelist = [documentsGlob],
                        Blacklist = ["**/.env", "**/secrets/**"]
                    },
                    Write = new FileSystemAccessConfig()
                }
            }
        };
    }

    private static (string BaseUrl, string Model) ResolveModelSettings(string backendDirectory)
    {
        var baseUrl = System.Environment.GetEnvironmentVariable("MOCHI_DEEPSEEK_BASE_URL");
        var model = System.Environment.GetEnvironmentVariable("MOCHI_DEEPSEEK_MODEL");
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
        var configured = System.Environment.GetEnvironmentVariable("MOCHI_BACKEND_EXE");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!File.Exists(configured))
            {
                throw new InvalidOperationException("MOCHI_BACKEND_EXE 指向的文件不存在：" + configured);
            }

            return Path.GetFullPath(configured);
        }

        var executableDirectory = Path.GetDirectoryName(OS.GetExecutablePath()) ?? "";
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

        var projectDirectory = Path.GetFullPath(Path.Combine(ProjectSettings.GlobalizePath("res://"), ".."));
        foreach (var configuration in new[] { "Debug", "Release" })
        {
            var candidate = Path.Combine(projectDirectory, "Mochi.Backend", "bin", configuration,
                "net11.0", "Mochi.Backend.exe");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException(
            "未找到 Mochi.Backend.exe。请先构建后端，或设置 MOCHI_BACKEND_EXE 指向它。");
    }
}
