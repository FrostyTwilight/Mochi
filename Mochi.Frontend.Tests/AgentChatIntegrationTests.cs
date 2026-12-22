using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;
using Mochi.Frontend.ViewModels;
using Mochi.Protocol.Sessions;

namespace Mochi.Frontend.Tests;

public sealed class AgentChatIntegrationTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "mochi-agent-ui-tests", Guid.NewGuid().ToString("N"));

    public AgentChatIntegrationTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaFact]
    public async Task RealAgent_ReusesBackend_AppliesWorkspaceAndToolPolicy()
    {
        var previousKey = Environment.GetEnvironmentVariable("MOCHI_BACKEND_API_KEY");
        var previousDataDir = Environment.GetEnvironmentVariable("MOCHI_DATA_DIR");
        var previousBackendExe = Environment.GetEnvironmentVariable("MOCHI_BACKEND_EXE");
        var previousBaseUrl = Environment.GetEnvironmentVariable("MOCHI_DEEPSEEK_BASE_URL");
        var previousModel = Environment.GetEnvironmentVariable("MOCHI_DEEPSEEK_MODEL");
        try
        {
            var dataDirectory = Path.Combine(_directory, "app-data");
            var workspace = Path.Combine(_directory, "workspace");
            Directory.CreateDirectory(workspace);
            await File.WriteAllTextAsync(Path.Combine(workspace, "note.txt"), "workspace-ok");

            await using var server = await FakeAgentModelServer.StartAsync();
            Environment.SetEnvironmentVariable("MOCHI_BACKEND_API_KEY", null);
            Environment.SetEnvironmentVariable("MOCHI_DATA_DIR", dataDirectory);
            Environment.SetEnvironmentVariable("MOCHI_BACKEND_EXE", FindBackendExecutable());
            Environment.SetEnvironmentVariable("MOCHI_DEEPSEEK_BASE_URL", server.BaseUrl);
            Environment.SetEnvironmentVariable("MOCHI_DEEPSEEK_MODEL", "deepseek-flash");

            var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
            store.UpdateSettings(new WorkbenchSettingsUpdate(
                workspace, ToolPolicyPreset.Custom, ["read"],
                AgentThinkingLevel.High, 4, ShowReasoning: true, ShowToolCalls: true,
                SendWithCtrlEnter: false, Theme: AppThemeMode.Dark, Accent: AppAccent.Teal,
                ProtectedApiKey: ApiKeyProtector.Protect("test-key")));
            var conversation = store.CreateConversation("真实 Agent 集成测试");
            var bus = new WorkbenchBus();
            string? toast = null;
            bus.ToastRequested += (message, _) => toast = message;
            await using var chat = new ChatViewModel(store, bus,
                new DialogCoordinator(new Window(), store, bus), new AgentChatService());
            chat.OpenConversation(conversation.Id);

            await chat.SendMessageAsync("请读取工作区里的 note.txt。");

            Assert.False(chat.IsReplying);
            var stored = store.FindConversation(conversation.Id);
            Assert.True(stored.BackendSessionId is not null, toast ?? "Agent run produced no session ID.");
            var reply = chat.Messages[^1];
            Assert.Equal("DeepSeek Agent", reply.OriginLabel);
            Assert.Equal("已读取工作区文件。", reply.Content);
            Assert.Equal("先读取工作区里的 note.txt，再回答。\n\n根据文件内容整理回答。",
                reply.Reasoning);
            var recordedToolCall = Assert.Single(reply.ToolCalls);
            Assert.Equal("read", recordedToolCall.Name);
            Assert.Equal("completed", recordedToolCall.Status);
            Assert.Equal("workspace-ok", recordedToolCall.Result);

            var bodies = server.RequestBodies;
            Assert.Equal(2, bodies.Length);
            Assert.Contains("\"reasoning_effort\":\"high\"", bodies[0]);
            using (var first = JsonDocument.Parse(bodies[0]))
            {
                var tools = first.RootElement.GetProperty("tools").EnumerateArray()
                    .Select(tool => tool.GetProperty("function").GetProperty("name").GetString())
                    .ToArray();
                Assert.Equal("read", Assert.Single(tools));
            }

            using (var second = JsonDocument.Parse(bodies[1]))
            {
                var toolMessage = second.RootElement.GetProperty("messages")
                    .EnumerateArray().Single(message =>
                        message.GetProperty("role").GetString() == "tool");
                Assert.Equal("workspace-ok", toolMessage.GetProperty("content").GetString());
            }

            var metadataPath = Path.Combine(dataDirectory, "agent-data", "sessions",
                stored.BackendSessionId, "metadata.json");
            var metadata = JsonSerializer.Deserialize<SessionMetadata>(
                await File.ReadAllTextAsync(metadataPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            Assert.NotNull(metadata);
            Assert.Equal(Path.GetFullPath(workspace), metadata.Workspace);

            var snapshotPath = Path.Combine(dataDirectory, "backend", "agent-session.conf.json");
            using (var snapshot = JsonDocument.Parse(await File.ReadAllTextAsync(snapshotPath)))
            {
                var fileSystem = snapshot.RootElement.GetProperty("app").GetProperty("filesystem");
                var expectedGlob = Path.GetFullPath(workspace).Replace('\\', '/') + "/**";
                Assert.Equal(expectedGlob, fileSystem.GetProperty("read").GetProperty("whitelist")[0].GetString());
                Assert.Equal(expectedGlob, fileSystem.GetProperty("write").GetProperty("whitelist")[0].GetString());
            }

            var backendPids = Process.GetProcessesByName("Mochi.Backend")
                .Select(process => process.Id).ToHashSet();
            Assert.NotEmpty(backendPids);

            chat.OpenConversation(conversation.Id);
            for (var attempt = 0; attempt < 200 && chat.IsLoadingMessages; attempt++)
            {
                await Task.Delay(50);
                Dispatcher.UIThread.RunJobs();
            }

            Assert.False(chat.IsLoadingMessages);
            Assert.Equal(2, chat.Messages.Count);
            var loadedReply = chat.Messages[^1];
            Assert.Equal("已读取工作区文件。", loadedReply.Content);
            Assert.Equal("先读取工作区里的 note.txt，再回答。\n\n根据文件内容整理回答。",
                loadedReply.Reasoning);
            var loadedToolCall = Assert.Single(loadedReply.ToolCalls);
            Assert.Equal("read", loadedToolCall.Name);
            Assert.Equal("workspace-ok", loadedToolCall.Result);
            Assert.Equal("completed", loadedToolCall.Status);

            await chat.SendMessageAsync("再确认一次。");

            var afterPids = Process.GetProcessesByName("Mochi.Backend")
                .Select(process => process.Id).ToHashSet();
            Assert.Equal(backendPids, afterPids);
            Assert.Equal(3, server.RequestBodies.Length);
            Assert.Equal("已读取工作区文件。", chat.Messages[^1].Content);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MOCHI_BACKEND_API_KEY", previousKey);
            Environment.SetEnvironmentVariable("MOCHI_DATA_DIR", previousDataDir);
            Environment.SetEnvironmentVariable("MOCHI_BACKEND_EXE", previousBackendExe);
            Environment.SetEnvironmentVariable("MOCHI_DEEPSEEK_BASE_URL", previousBaseUrl);
            Environment.SetEnvironmentVariable("MOCHI_DEEPSEEK_MODEL", previousModel);
        }
    }

    private static string FindBackendExecutable()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        var configuration = directory.Parent!.Name;
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "Mochi.slnx")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(directory!.FullName, "Mochi.Backend", "bin",
            configuration, "net11.0", "Mochi.Backend.exe");
    }
}
