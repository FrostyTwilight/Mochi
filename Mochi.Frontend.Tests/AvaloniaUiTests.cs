using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Mochi.Frontend;
using Mochi.Frontend.Core;
using Mochi.Frontend.Markdown;
using Mochi.Frontend.Services;
using Mochi.Frontend.ViewModels;
using Mochi.Frontend.Views;
using Mochi.Client.Agents;
using System.Runtime.Versioning;

[assembly: AvaloniaTestApplication(typeof(Mochi.Frontend.Tests.TestAppBuilder))]
[assembly: SupportedOSPlatform("windows")]

namespace Mochi.Frontend.Tests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .UseSkia();
}

public sealed class AvaloniaUiTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mochi-avalonia-ui-tests", Guid.NewGuid().ToString("N"));

    public AvaloniaUiTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }

    [AvaloniaFact]
    public async Task MainWindow_Renders_AndPersistsSidebarWidth()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        store.AddRecord("这是一条本地记录。", "灵感", "速记");
        store.SetSidebarWidth(330);
        var window = new MainWindow(store, new WorkbenchBus()) { Width = 1280, Height = 800 };
        window.Show();
        try
        {
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            SaveScreenshot(window, "home-1280x800.png");
            Assert.Equal(330, window.SidebarWidth);

            window.SidebarWidth = 360;
            await Task.Delay(450);

            var reopened = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
            Assert.Equal(360, reopened.Data.Settings.SidebarWidth);
            Assert.Equal(360, window.SidebarWidth);

            window.SidebarWidth = 100;
            Assert.Equal(WorkbenchSettings.MinSidebarWidth, window.SidebarWidth);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void MainWindow_ComposerSearchAndNavigation_WorkTogether()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var window = new MainWindow(store, new WorkbenchBus()) { Width = 1280, Height = 800 };
        window.Show();
        try
        {
            var viewModel = window.ViewModel;
            viewModel.Composer.Input = "需要补充一份周末补货的对照表。";
            viewModel.Composer.SubmitNow();

            Assert.Single(store.Data.Records);
            Assert.Single(viewModel.Home.Records);
            Assert.True(viewModel.Home.HasRecords);
            Assert.Equal("", viewModel.Composer.Input);

            viewModel.ShowRecordsCommand.Execute(null);
            Assert.True(viewModel.IsRecordsVisible);
            Assert.Single(viewModel.Records.Records);
            SaveScreenshot(window, "records-1280x800.png");

            viewModel.Records.SearchQuery = "不存在的关键词";
            Assert.Empty(viewModel.Records.Records);
            Assert.True(viewModel.Records.HasNoRecords);

            viewModel.Records.SearchQuery = "补货";
            Assert.Single(viewModel.Records.Records);

            viewModel.NewConversationCommand.Execute(null);
            Assert.True(viewModel.IsChatVisible);
            Assert.NotNull(viewModel.Chat.CurrentConversation());
            Assert.False(viewModel.Chat.HasMessages);
            Assert.True(viewModel.Chat.ShowEmpty);
            SaveScreenshot(window, "chat-empty-1280x800.png");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void MainWindow_EnterInComposerSavesRecord()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var window = new MainWindow(store, new WorkbenchBus()) { Width = 1280, Height = 800 };
        window.Show();
        try
        {
            var composer = window.FindControl<TextBox>("ComposerInput");
            Assert.NotNull(composer);
            window.ViewModel.Composer.Input = "键盘回车测试记录";
            composer.Focus();
            Dispatcher.UIThread.RunJobs();

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, "\r");
            Dispatcher.UIThread.RunJobs();

            Assert.Single(store.Data.Records);
            Assert.Equal("键盘回车测试记录", store.Data.Records[0].Content);
            Assert.Equal("", window.ViewModel.Composer.Input);

            window.ViewModel.Composer.Input = "多行输入";
            composer.Focus();
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
            Dispatcher.UIThread.RunJobs();

            Assert.Single(store.Data.Records);
            Assert.Contains("\n", composer.Text);

            store.CycleSendShortcut();
            window.ViewModel.Composer.Input = "Ctrl 回车发送";
            composer.Focus();
            Dispatcher.UIThread.RunJobs();
            window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(2, store.Data.Records.Count);
            Assert.Equal("Ctrl 回车发送", store.Data.Records[^1].Content);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ChatViewModel_StreamsReplyAndStoresBackendSession()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var bus = new WorkbenchBus();
        var conversation = store.CreateConversation("流式测试");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chat = CreateChat(store, bus, new FakeAgentChatService
        {
            Run = async (sessionId, prompt, settings, observer, onChunk, cancellationToken) =>
            {
                var runId = Guid.NewGuid();
                var backendSessionId = sessionId ?? "backend-session-1";
                var toolCall = new AgentToolCall("call-1", "read", """{"path":"note.txt"}""");
                await observer.OnEventAsync(new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallDecided,
                    RunId = runId,
                    SessionId = backendSessionId,
                    Step = 1,
                    ToolCall = toolCall,
                    Decision = ToolDecision.Run
                });
                await onChunk(Chunk(runId, backendSessionId, "**你好**"), cancellationToken);
                await onChunk(Chunk(runId, backendSessionId, "", "先读取 note.txt。"), cancellationToken);
                await gate.Task.WaitAsync(cancellationToken);
                await observer.OnEventAsync(new AgentEvent
                {
                    Kind = AgentEventKind.ToolCallCompleted,
                    RunId = runId,
                    SessionId = backendSessionId,
                    Step = 1,
                    ToolCall = toolCall,
                    ToolResult = new AgentToolResult("call-1", "note content", 1)
                });
                await onChunk(Chunk(runId, backendSessionId, "，世界"), cancellationToken);
                return new AgentRunResult
                {
                    RunId = runId,
                    SessionId = backendSessionId,
                    Outcome = AgentRunOutcome.Completed,
                    Steps = 1,
                    Text = "fallback"
                };
            }
        });
        chat.OpenConversation(conversation.Id);

        var send = chat.SendMessageAsync("你好");

        Assert.True(chat.IsReplying);
        Assert.Equal(2, chat.Messages.Count);
        Assert.Equal("**你好**", chat.Messages[1].Content);
        Assert.Equal("先读取 note.txt。", chat.Messages[1].Reasoning);
        Assert.True(chat.Messages[1].IsReasoningVisible);
        var pendingToolCall = Assert.Single(chat.Messages[1].ToolCalls);
        Assert.Equal("read", pendingToolCall.Name);
        Assert.Equal("running", pendingToolCall.Status);
        gate.SetResult();
        await send;

        Assert.False(chat.IsReplying);
        Assert.Equal("backend-session-1", store.FindConversation(conversation.Id).BackendSessionId);
        Assert.Equal(2, chat.Messages.Count);
        Assert.Equal("**你好**，世界", chat.Messages[^1].Content);
        Assert.Equal("DeepSeek Agent", chat.Messages[^1].OriginLabel);
        Assert.Equal("先读取 note.txt。", chat.Messages[^1].Reasoning);
        var storedToolCall = Assert.Single(chat.Messages[^1].ToolCalls);
        Assert.Equal("completed", storedToolCall.Status);
        Assert.Equal("note content", storedToolCall.Result);
    }

    [AvaloniaFact]
    public async Task ChatViewModel_CancelledTurnAppendsLocalStopNote()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var bus = new WorkbenchBus();
        var conversation = store.CreateConversation("取消测试");
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var chat = CreateChat(store, bus, new FakeAgentChatService
        {
            Run = async (sessionId, prompt, settings, observer, onChunk, cancellationToken) =>
            {
                await onChunk(Chunk(Guid.NewGuid(), sessionId ?? "backend-session-2", "部分回复"), cancellationToken);
                started.SetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
                throw new InvalidOperationException("unreachable");
            }
        });
        chat.OpenConversation(conversation.Id);

        var send = chat.SendMessageAsync("请继续");
        await started.Task;
        chat.CancelReply();
        await send;

        Assert.False(chat.IsReplying);
        Assert.Equal("已停止这次回复。", chat.Messages[^1].Content);
        Assert.Equal("本地说明", chat.Messages[^1].OriginLabel);
    }

    [AvaloniaFact]
    public async Task ChatViewModel_FailedTurnReportsToastWithoutFakeReply()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var bus = new WorkbenchBus();
        string? toast = null;
        bool wasError = false;
        bus.ToastRequested += (message, error) =>
        {
            toast = message;
            wasError = error;
        };
        var conversation = store.CreateConversation("失败测试");
        var chat = CreateChat(store, bus, new FakeAgentChatService
        {
            Run = (_, _, _, _, _, _) => Task.FromResult(new AgentRunResult
            {
                RunId = Guid.NewGuid(),
                SessionId = "backend-session-failed",
                Outcome = AgentRunOutcome.Failed,
                Error = new InvalidOperationException("network down")
            })
        });
        chat.OpenConversation(conversation.Id);

        await chat.SendMessageAsync("这次会失败");

        Assert.False(chat.IsReplying);
        Assert.Equal("这次会失败", Assert.Single(chat.Messages).Content);
        Assert.Equal("对话失败：network down", toast);
        Assert.True(wasError);
    }

    [AvaloniaFact]
    public void QuickCapture_CtrlEnterSavesAndCloseHides()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var bus = new WorkbenchBus();
        var owner = new Window { Width = 800, Height = 600 };
        owner.Show();
        var quick = new QuickCaptureWindow(store, bus);
        try
        {
            quick.OpenWindow(owner);
            var edit = quick.FindControl<TextBox>("CaptureEdit");
            Assert.NotNull(edit);
            edit.Text = "悬窗键盘收下测试";
            edit.Focus();
            Dispatcher.UIThread.RunJobs();

            quick.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, "\r");
            Dispatcher.UIThread.RunJobs();

            var record = Assert.Single(store.Data.Records);
            Assert.Equal("悬窗键盘收下测试", record.Content);
            Assert.Equal("速记悬窗", record.Source);
            Assert.Equal("", edit.Text);

            quick.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(quick.IsVisible);
        }
        finally
        {
            quick.CloseForShutdown();
            owner.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void MainWindow_GlobalShortcutOpensQuickCapture()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var window = new MainWindow(store, new WorkbenchBus()) { Width = 1280, Height = 800 };
        window.Show();
        try
        {
            window.KeyPress(Key.Space, RawInputModifiers.Control | RawInputModifiers.Shift,
                PhysicalKey.Space, " ");
            Dispatcher.UIThread.RunJobs();

            var capture = window.OwnedWindows.OfType<QuickCaptureWindow>().SingleOrDefault();
            Assert.NotNull(capture);
            Assert.True(capture.IsVisible);
            capture.CloseForShutdown();
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void SettingsDialog_SavesWorkspaceAndCustomToolPolicy()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var workspace = Path.Combine(_directory, "workspace");
        Directory.CreateDirectory(workspace);
        var dialog = new SettingsDialog(store) { Width = 680 };
        dialog.Show();
        try
        {
            var field = dialog.FindControl<TextBox>("WorkspaceField");
            var policy = dialog.FindControl<ComboBox>("PolicyCombo");
            Assert.NotNull(field);
            Assert.NotNull(policy);

            field.Text = workspace;
            policy.SelectedIndex = (int)ToolPolicyPreset.FullAccess;
            Dispatcher.UIThread.RunJobs();
            SaveScreenshot(dialog, "settings-dialog.png");

            var shell = dialog.ToolOptions.Single(option => option.Name == "shell");
            Assert.True(shell.IsSelected);
            Assert.False(shell.IsEnabled);

            policy.SelectedIndex = (int)ToolPolicyPreset.Custom;
            Dispatcher.UIThread.RunJobs();
            Assert.True(shell.IsEnabled);
            shell.IsSelected = false;

            var thinking = dialog.FindControl<ComboBox>("ThinkingCombo");
            var maxSteps = dialog.FindControl<NumericUpDown>("MaxStepsInput");
            var showReasoning = dialog.FindControl<CheckBox>("ShowReasoningCheck");
            var showToolCalls = dialog.FindControl<CheckBox>("ShowToolCallsCheck");
            var ctrlEnter = dialog.FindControl<CheckBox>("CtrlEnterCheck");
            var apiKey = dialog.FindControl<TextBox>("ApiKeyField");
            var theme = dialog.FindControl<ComboBox>("ThemeCombo");
            var accent = dialog.FindControl<ComboBox>("AccentCombo");
            Assert.NotNull(thinking);
            Assert.NotNull(maxSteps);
            Assert.NotNull(showReasoning);
            Assert.NotNull(showToolCalls);
            Assert.NotNull(ctrlEnter);
            Assert.NotNull(apiKey);
            Assert.NotNull(theme);
            Assert.NotNull(accent);
            thinking.SelectedIndex = (int)AgentThinkingLevel.High;
            maxSteps.Value = 27;
            showReasoning.IsChecked = false;
            showToolCalls.IsChecked = false;
            ctrlEnter.IsChecked = true;
            apiKey.Text = "sk-unit-test-secret";
            theme.SelectedIndex = (int)AppThemeMode.Dark;
            accent.SelectedIndex = (int)AppAccent.Rose;
            SaveScreenshot(dialog, "settings-dialog-custom.png");

            var save = dialog.FindControl<Button>("SaveButton");
            Assert.NotNull(save);
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Path.GetFullPath(workspace), store.Data.Settings.WorkspacePath);
            Assert.Equal(ToolPolicyPreset.Custom, store.Data.Settings.ToolPolicy);
            Assert.DoesNotContain("shell", store.Data.Settings.CustomAllowedTools);
            Assert.Contains("read", store.Data.Settings.CustomAllowedTools);
            Assert.Equal(AgentThinkingLevel.High, store.Data.Settings.Thinking);
            Assert.Equal(27, store.Data.Settings.AgentMaxSteps);
            Assert.False(store.Data.Settings.ShowReasoning);
            Assert.False(store.Data.Settings.ShowToolCalls);
            Assert.True(store.Data.Settings.SendWithCtrlEnter);
            Assert.Equal(AppThemeMode.Dark, store.Data.Settings.Theme);
            Assert.Equal(AppAccent.Rose, store.Data.Settings.Accent);
            Assert.Equal("sk-unit-test-secret",
                ApiKeyProtector.Unprotect(store.Data.Settings.ProtectedApiKey));
            Assert.DoesNotContain("sk-unit-test-secret",
                File.ReadAllText(Path.Combine(_directory, "workbench.json")));
        }
        finally
        {
            if (dialog.IsVisible)
            {
                dialog.Close(false);
            }

            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task MainWindow_SettingsCommandSavesWorkspaceAndUpdatesSidebar()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var workspace = Path.Combine(_directory, "command-workspace");
        Directory.CreateDirectory(workspace);
        var window = new MainWindow(store, new WorkbenchBus()) { Width = 1280, Height = 800 };
        window.Show();
        try
        {
            window.ViewModel.OpenSettingsCommand.Execute(null);
            await Task.Delay(80);
            Dispatcher.UIThread.RunJobs();

            var dialog = window.OwnedWindows.OfType<SettingsDialog>().SingleOrDefault();
            Assert.NotNull(dialog);
            var field = dialog.FindControl<TextBox>("WorkspaceField");
            var save = dialog.FindControl<Button>("SaveButton");
            Assert.NotNull(field);
            Assert.NotNull(save);
            field.Text = workspace;
            save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Delay(80);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(Path.GetFullPath(workspace), store.Data.Settings.WorkspacePath);
            Assert.Equal("⌂  工作区 · command-workspace", window.ViewModel.WorkspaceLabel);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task ChatView_ShowsReasoningAndToolCalls()
    {
        var store = WorkbenchStore.Open(Path.Combine(_directory, "workbench.json"));
        var workspace = Path.Combine(_directory, "chat-workspace");
        Directory.CreateDirectory(workspace);
        store.UpdateSettings(new WorkbenchSettingsUpdate(
            workspace, ToolPolicyPreset.Custom, ["read"], AgentThinkingLevel.High, 8,
            ShowReasoning: true, ShowToolCalls: true, SendWithCtrlEnter: false));
        var conversation = store.CreateConversation("思维链展示");
        store.SetBackendSessionId(conversation.Id, "backend-session-display");
        var history = new[]
        {
            new ChatMessage
            {
                Role = "user",
                Content = "读取工作区里的 note.txt。",
                Origin = "local",
                CreatedAt = DateTimeOffset.Now.AddMinutes(-1)
            },
            new ChatMessage
            {
                Role = "assistant",
                Content = "已读取工作区文件。",
                Origin = "deepseek",
                Reasoning = "先读取工作区里的 note.txt，再根据内容回答。",
                ToolCalls =
                [
                    new ChatToolCall
                    {
                        Id = "call-read",
                        Name = "read",
                        Arguments = """{"path":"note.txt"}""",
                        Status = "completed",
                        Result = "workspace-ok"
                    }
                ],
                CreatedAt = DateTimeOffset.Now
            }
        };
        var bus = new WorkbenchBus();
        var chat = CreateChat(store, bus, new FakeAgentChatService
        {
            Run = (_, _, _, _, _, _) => throw new InvalidOperationException("not used"),
            GetMessages = (_, _, _) => Task.FromResult<IReadOnlyList<ChatMessage>>(history)
        });
        chat.OpenConversation(conversation.Id);
        for (var attempt = 0; attempt < 100 && chat.IsLoadingMessages; attempt++)
        {
            await Task.Delay(10);
            Dispatcher.UIThread.RunJobs();
        }

        Assert.False(chat.IsLoadingMessages);
        var window = new Window
        {
            Width = 1280,
            Height = 800,
            Content = new ChatView { DataContext = chat }
        };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();

            var assistant = chat.Messages[1];
            Assert.True(assistant.IsReasoningVisible);
            Assert.True(assistant.IsToolCallsVisible);
            Assert.Equal("先读取工作区里的 note.txt，再根据内容回答。", assistant.Reasoning);
            Assert.Equal("completed", Assert.Single(assistant.ToolCalls).Status);
            Assert.Contains(window.GetVisualDescendants().OfType<SelectableTextBlock>(),
                block => block.Text == "读取工作区里的 note.txt。");
            SaveScreenshot(window, "chat-reasoning-tools.png");

            var hidden = new MessageViewModel(
                history[^1],
                new WorkbenchSettings { ShowReasoning = false, ShowToolCalls = false });
            Assert.False(hidden.IsReasoningVisible);
            Assert.False(hidden.IsToolCallsVisible);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public void ThemeManager_AppliesModeAndAccentResources()
    {
        try
        {
            ThemeManager.Apply(new WorkbenchSettings
            {
                Theme = AppThemeMode.Dark,
                Accent = AppAccent.Rose
            });
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeVariant.Dark, Application.Current!.RequestedThemeVariant);
            Assert.True(ThemeManager.IsDark);
            var resources = Assert.IsType<ResourceDictionary>(Application.Current.Resources);
            var dark = Assert.IsAssignableFrom<ResourceDictionary>(
                resources.ThemeDictionaries[ThemeVariant.Dark]);
            Assert.Equal(Color.Parse("#FF8BA7"),
                Assert.IsAssignableFrom<ISolidColorBrush>(dark["AccentBrush"]).Color);
            Assert.Equal(Color.Parse("#202020"),
                Assert.IsAssignableFrom<ISolidColorBrush>(dark["AppBackgroundBrush"]).Color);
            var markdown = new MarkdownBlock { Markdown = "深色正文" };
            Assert.Equal(Color.Parse("#FFFFFF"),
                Assert.IsAssignableFrom<ISolidColorBrush>(
                    Assert.IsType<Run>(markdown.Inlines![0]).Foreground).Color);

            var store = WorkbenchStore.Open(Path.Combine(_directory, "theme.json"));
            store.AddRecord("深色主题示例记录", "学习", "速记");
            store.UpdateSettings(new WorkbenchSettingsUpdate(
                _directory, ToolPolicyPreset.ReadOnly, WorkbenchTools.ReadOnlyTools,
                AgentThinkingLevel.Low, 16, ShowReasoning: true, ShowToolCalls: true,
                SendWithCtrlEnter: false, Theme: AppThemeMode.Dark, Accent: AppAccent.Rose));
            ThemeManager.Apply(store.Data.Settings);
            var window = new MainWindow(store, new WorkbenchBus()) { Width = 1280, Height = 800 };
            window.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                SaveScreenshot(window, "home-dark-rose.png");
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            ThemeManager.Apply(new WorkbenchSettings { Theme = AppThemeMode.System });
            Assert.Equal(ThemeVariant.Default, Application.Current.RequestedThemeVariant);
        }
        finally
        {
            ThemeManager.Apply(new WorkbenchSettings());
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static ChatViewModel CreateChat(WorkbenchStore store, WorkbenchBus bus, IAgentChatService chatService)
    {
        var owner = new Window();
        return new ChatViewModel(store, bus, new DialogCoordinator(owner, store, bus), chatService);
    }

    private static void SaveScreenshot(Window window, string fileName)
    {
        var directory = Environment.GetEnvironmentVariable("MOCHI_UI_SCREENSHOT_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        window.CaptureRenderedFrame()?.Save(Path.Combine(directory, fileName), new PngBitmapEncoderOptions());
    }

    private static AgentChunk Chunk(Guid runId, string sessionId, string content, string? reasoning = null) =>
        new(runId, sessionId, 1, 1, 0, content, reasoning, null, 0);

    private sealed class FakeAgentChatService : IAgentChatService
    {
        public required Func<string?, string, WorkbenchSettings, IAgentObserver, AgentChunkHandler, CancellationToken, Task<AgentRunResult>> Run { get; init; }
        public Func<string, WorkbenchSettings, CancellationToken, Task<IReadOnlyList<ChatMessage>>>? GetMessages { get; init; }

        public Task<AgentRunResult> RunAsync(string? backendSessionId, string prompt,
            WorkbenchSettings settings, IAgentObserver observer, AgentChunkHandler onChunk,
            CancellationToken cancellationToken) =>
            Run(backendSessionId, prompt, settings, observer, onChunk, cancellationToken);

        public Task DeleteBackendSessionAsync(string? backendSessionId, WorkbenchSettings settings) => Task.CompletedTask;

        public Task<IReadOnlyList<ChatMessage>> GetMessagesAsync(string backendSessionId,
            WorkbenchSettings settings, CancellationToken cancellationToken) =>
            GetMessages?.Invoke(backendSessionId, settings, cancellationToken) ??
            Task.FromResult<IReadOnlyList<ChatMessage>>([]);
    }
}
