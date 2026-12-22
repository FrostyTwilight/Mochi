using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>
/// Thin application shell: single-instance guard, workspace lifetime, sidebar,
/// topbar and the shared composer. Pages own their own behavior.
/// </summary>
public partial class Main : Control
{
    private const string WindowTitle = "Mochi · 思考工作台";
    private const string InstanceMutexName = @"Local\Mochi.Frontend.SingleInstance";
    private const string ViewRoot = "App/MainColumn/ContentMargin/ContentHost/";

    private static System.Threading.Mutex? _instanceMutex;
    private bool _ownsMutex;
    private WorkbenchStore _store = null!;
    private WorkbenchBus _bus = null!;
    private DialogCoordinator _dialogs = null!;
    private AppView _view = AppView.Home;
    private string _conversationQuery = "";
    private int _toastVersion;
    private PackedScene _conversationRowScene = null!;

    private HomePage _homePage = null!;
    private RecordsPage _recordsPage = null!;
    private ChatPage _chatPage = null!;
    private QuickCaptureWindow _captureWindow = null!;

    private Button _homeButton = null!;
    private Button _recordsButton = null!;
    private Button _newConversationButton = null!;
    private Button _quickCaptureButton = null!;
    private Button _shortcutButton = null!;
    private Button _pinButton = null!;
    private Button _renameButton = null!;
    private Button _deleteConversationButton = null!;
    private LineEdit _conversationSearch = null!;
    private VBoxContainer _conversationList = null!;
    private Label _conversationCountLabel = null!;
    private Label _topbarTitle = null!;
    private PanelContainer _toast = null!;
    private Label _toastLabel = null!;
    private ComposerBar _composer = null!;

    public override void _Ready()
    {
        GetWindow().Title = WindowTitle;
        GetWindow().MinSize = new Vector2I(1120, 720);
        if (!AcquireSingleInstance())
        {
            GetTree().Quit();
            return;
        }

        var dataOverride = System.Environment.GetEnvironmentVariable("MOCHI_DATA_PATH");
        var dataPath = !string.IsNullOrWhiteSpace(dataOverride)
            ? dataOverride
            : Path.Combine(ProjectSettings.GlobalizePath("user://"), "workbench.json");
        try
        {
            _store = WorkbenchStore.Open(dataPath, seedOnFirstRun: true);
        }
        catch (Exception exception)
        {
            OS.Alert("Mochi 无法读取工作台数据",
                $"{exception.Message}\n\n数据文件：{dataPath}\n\n请修复或备份该文件后重新打开 Mochi。");
            GetTree().Quit(1);
            return;
        }

        _bus = new WorkbenchBus();
        _dialogs = new DialogCoordinator(
            GetNode<ConfirmDialog>("DialogLayer/ConfirmDialog"),
            GetNode<TextPromptDialog>("DialogLayer/TextPromptDialog"),
            GetNode<RecordEditorDialog>("DialogLayer/RecordEditorDialog"),
            GetNode<CategoryManagerDialog>("DialogLayer/CategoryManagerDialog"),
            _store, _bus);
        _captureWindow = GetNode<QuickCaptureWindow>("QuickCaptureWindow");
        _captureWindow.Configure(_store);
        _conversationRowScene = GD.Load<PackedScene>("res://scene/components/conversation_row.tscn");
        BindShellNodes();
        InitializePages();
        WireBus();
        WireShellEvents();
        SetView(AppView.Home);

#if DEBUG
        if (System.Environment.GetEnvironmentVariable("MOCHI_SMOKE_TEST") == "1")
        {
            DevSmokeTest.Run(this);
        }
#endif
    }

    public override void _ExitTree()
    {
        _chatPage?.CancelReply();
        if (_ownsMutex && _instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key)
        {
            return;
        }

        if (key.Keycode == Key.Space && (key.CtrlPressed || key.MetaPressed) && key.ShiftPressed &&
            !_dialogs.HasOpenDialog)
        {
            _captureWindow.OpenWindow();
            GetViewport().SetInputAsHandled();
            return;
        }

        if (key.Keycode == Key.Escape && _dialogs.CloseTopmost())
        {
            GetViewport().SetInputAsHandled();
        }
    }

    private bool AcquireSingleInstance()
    {
        _instanceMutex = new System.Threading.Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        _ownsMutex = createdNew;
        if (createdNew)
        {
            return true;
        }

        _instanceMutex.Dispose();
        _instanceMutex = null;
        var existing = FindWindow(null, WindowTitle);
        if (existing == IntPtr.Zero)
        {
            existing = FindWindow(null, WindowTitle + " (DEBUG)");
        }

        if (existing != IntPtr.Zero)
        {
            ShowWindowAsync(existing, 9);
            SetForegroundWindow(existing);
        }

        return false;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr handle, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);

    private void BindShellNodes()
    {
        _homePage = GetNode<HomePage>(ViewRoot + "HomeView");
        _recordsPage = GetNode<RecordsPage>(ViewRoot + "RecordsView");
        _chatPage = GetNode<ChatPage>(ViewRoot + "ChatView");

        _homeButton = GetNode<Button>("%HomeButton");
        _recordsButton = GetNode<Button>("%RecordsButton");
        _newConversationButton = GetNode<Button>("%NewConversationButton");
        _quickCaptureButton = GetNode<Button>("%QuickCaptureButton");
        _shortcutButton = GetNode<Button>("%ShortcutButton");
        _pinButton = GetNode<Button>("%PinButton");
        _renameButton = GetNode<Button>("%RenameButton");
        _deleteConversationButton = GetNode<Button>("%DeleteConversationButton");
        _conversationSearch = GetNode<LineEdit>("%ConversationSearch");
        _conversationList = GetNode<VBoxContainer>("%ConversationList");
        _conversationCountLabel = GetNode<Label>("%ConversationCountLabel");
        _topbarTitle = GetNode<Label>("%TopbarTitle");
        _toast = GetNode<PanelContainer>("%Toast");
        _toastLabel = GetNode<Label>("%ToastLabel");
        _composer = new ComposerBar(
            _store, _bus,
            GetNode<Control>("App/MainColumn/ComposerHost"),
            GetNode<TextEdit>("%ComposerInput"),
            GetNode<Label>("%ModeLabel"),
            GetNode<Label>("%CategoryCaption"),
            GetNode<OptionButton>("%CategoryOption"),
            GetNode<Label>("%ComposerStatusLabel"),
            GetNode<Label>("%HintLabel"),
            GetNode<Button>("%StopButton"),
            GetNode<Button>("%SendButton"),
            text => _ = _chatPage.SendMessageAsync(text),
            () =>
            {
                _chatPage.CancelReply();
            });
    }

    private void InitializePages()
    {
        _homePage.Initialize(_store, _bus, _dialogs);
        _recordsPage.Initialize(_store, _bus, _dialogs);
        _chatPage.Initialize(_store, _bus, _dialogs);
    }

    private void WireBus()
    {
        _bus.NavigationRequested += SetView;
        _bus.OpenConversationRequested += id =>
        {
            _chatPage.OpenConversation(id);
            SetView(AppView.Chat);
            Callable.From(_composer.Focus).CallDeferred();
        };
        _bus.RecordsChanged += OnRecordsChanged;
        _bus.ConversationsChanged += OnConversationsChanged;
        _bus.WorkChanged += UpdateComposer;
        _bus.ToastRequested += ShowToast;
        _bus.ImportRequested += OpenImportDialog;
        _bus.NewConversationRequested += OnNewConversation;
        _bus.FocusComposerRequested += () => _composer.Focus();
        _bus.QuickAskRequested += prompt =>
        {
            _composer.Input.Text = prompt;
            _composer.SubmitNow();
        };
    }

    private void WireShellEvents()
    {
        _homeButton.Pressed += () => _bus.Navigate(AppView.Home);
        _recordsButton.Pressed += () => _bus.Navigate(AppView.Records);
        _newConversationButton.Pressed += OnNewConversation;
        _quickCaptureButton.Pressed += () => _captureWindow.OpenWindow();
        _captureWindow.RecordSaved += () =>
        {
            _bus.Notify("速记已收下，可在工作台或记录库中继续整理。");
            _bus.RecordsUpdated();
        };
        _shortcutButton.Pressed += OnToggleShortcut;
        _pinButton.Pressed += () => _chatPage.TogglePinCurrent();
        _renameButton.Pressed += () => _chatPage.RenameCurrent();
        _deleteConversationButton.Pressed += () => _chatPage.DeleteCurrent();
        _conversationSearch.TextChanged += text =>
        {
            _conversationQuery = text;
            RefreshConversationList();
        };
    }

    private void SetView(AppView view)
    {
        _view = view;
        _homePage.Visible = view == AppView.Home;
        _recordsPage.Visible = view == AppView.Records;
        _chatPage.Visible = view == AppView.Chat;

        switch (view)
        {
            case AppView.Home:
                _homePage.Refresh();
                break;
            case AppView.Records:
                _recordsPage.Refresh();
                break;
            case AppView.Chat:
                _chatPage.Refresh();
                break;
        }

        RefreshSidebar();
        UpdateTopbar();
        UpdateComposer();
    }

    private void OnNewConversation()
    {
        _chatPage.NewConversation();
        SetView(AppView.Chat);
        Callable.From(_composer.Focus).CallDeferred();
    }

    private void OnRecordsChanged()
    {
        RefreshSidebar();
        UpdateComposer();
    }

    private void OnConversationsChanged()
    {
        RefreshSidebar();
        UpdateTopbar();
    }

    private void RefreshSidebar()
    {
        _homeButton.SetPressedNoSignal(_view == AppView.Home);
        _recordsButton.SetPressedNoSignal(_view == AppView.Records);
        _recordsButton.Text = $"▤  记录库   {_store.Data.Records.Count}";
        _shortcutButton.Text = _store.Data.Settings.SendWithCtrlEnter
            ? "发送方式  ·  Ctrl+Enter"
            : "发送方式  ·  Enter";
        _conversationCountLabel.Text = _store.Data.Conversations.Count.ToString();
        RefreshConversationList();
    }

    private void RefreshConversationList()
    {
        Clear(_conversationList);
        foreach (var conversation in _store.SearchConversations(_conversationQuery))
        {
            var row = _conversationRowScene.Instantiate<ConversationRow>();
            _conversationList.AddChild(row);
            var active = _view == AppView.Chat && _chatPage.CurrentConversation()?.Id == conversation.Id;
            row.Bind(conversation, active);
            var conversationId = conversation.Id;
            row.Selected += id => Callable.From(() => _bus.OpenConversation(id)).CallDeferred();
        }
    }

    private void UpdateTopbar()
    {
        var conversation = _view == AppView.Chat ? _chatPage.CurrentConversation() : null;
        _topbarTitle.Text = _view switch
        {
            AppView.Home => "工作台",
            AppView.Records => "记录库",
            _ => conversation is null
                ? "新对话"
                : $"{conversation.Title}  ·  {conversation.Messages.Count} 条消息"
        };
        var chat = _view == AppView.Chat;
        _pinButton.Visible = chat && conversation is not null;
        _renameButton.Visible = chat && conversation is not null;
        _deleteConversationButton.Visible = chat && conversation is not null;
        if (conversation is not null)
        {
            _pinButton.Text = conversation.IsPinned ? "取消置顶" : "置顶";
        }
    }

    // --------------------------------------------------------------- composer

    private void UpdateComposer() => _composer.Update(_view, _chatPage.IsReplying);

    private void OnToggleShortcut()
    {
        _store.CycleSendShortcut();
        RefreshSidebar();
        UpdateComposer();
        ShowToast(_store.Data.Settings.SendWithCtrlEnter
            ? "已切换：Ctrl+Enter 发送，Enter 换行"
            : "已切换：Enter 发送，Ctrl+Enter 换行");
    }


    // ------------------------------------------------------- import and toast

    private void OpenImportDialog()
    {
        var dialog = new FileDialog
        {
            Title = "导入文本到记录库",
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Access = FileDialog.AccessEnum.Filesystem,
            UseNativeDialog = true,
            CurrentDir = OS.GetSystemDir(OS.SystemDir.Documents),
            Filters = ["*.txt, *.md, *.json, *.csv ; 文本文件"]
        };
        dialog.FileSelected += path =>
        {
            ImportTextFile(path);
            dialog.QueueFree();
        };
        dialog.Canceled += () => dialog.QueueFree();
        AddChild(dialog);
        dialog.PopupCentered(new Vector2I(860, 560));
    }

    private void ImportTextFile(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > 2 * 1024 * 1024)
        {
            ShowToast("文件超过 2 MB，请拆分后再导入。", error: true);
            return;
        }

        var text = File.ReadAllText(path, Encoding.UTF8).Trim();
        if (text.Length == 0)
        {
            ShowToast("文件是空的，没有可导入的内容。", error: true);
            return;
        }

        var category = _recordsPage.ActiveCategory.Length > 0
            ? _recordsPage.ActiveCategory
            : WorkbenchStore.Uncategorized;
        _store.AddRecord(text, category, "导入 · " + Path.GetFileName(path));
        _bus.Notify($"已导入 1 条记录 · {Path.GetFileName(path)}");
        _bus.RecordsUpdated();
    }

    private void ShowToast(string message, bool error = false) => _ = ShowToastAsync(message, error);

    private async Task ShowToastAsync(string message, bool error = false)
    {
        var version = ++_toastVersion;
        _toastLabel.Text = message;
        _toast.ThemeTypeVariation = error ? "ToastErrorPanel" : "ToastPanel";
        _toast.Visible = true;
        await ToSignal(GetTree().CreateTimer(2.6), SceneTreeTimer.SignalName.Timeout);
        if (version == _toastVersion && IsInstanceValid(_toast))
        {
            _toast.Visible = false;
        }
    }

    private static void Clear(Node container)
    {
        foreach (var child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }

    // Internal handles for the debug-only smoke test in DevSmokeTest.cs.
    internal WorkbenchStore Store => _store;
    internal WorkbenchBus Bus => _bus;
    internal DialogCoordinator Dialogs => _dialogs;
    internal HomePage Home => _homePage;
    internal RecordsPage Records => _recordsPage;
    internal ChatPage Chat => _chatPage;
    internal QuickCaptureWindow CaptureWindow => _captureWindow;
    internal AppView CurrentView => _view;
    internal TextEdit ComposerInput => _composer.Input;
    internal Button SendButton => _composer.SendButton;
    internal Button StopButton => _composer.StopButton;
    internal Button ShortcutButton => _shortcutButton;
    internal Button HomeNavButton => _homeButton;
    internal Button NewConversationButton => _newConversationButton;
    internal Button PinButton => _pinButton;
    internal Button QuickCaptureButton => _quickCaptureButton;
}
