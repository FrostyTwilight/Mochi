using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.ViewModels;

/// <summary>Application shell state: navigation, sidebar, top bar, toasts and cross-page actions.</summary>
public sealed class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;
    private readonly DialogCoordinator _dialogs;
    private AppView _view = AppView.Home;
    private string _conversationQuery = "";
    private string _topbarTitle = "工作台";
    private string _recordsNavText = "";
    private string _conversationCountText = "0";
    private string _shortcutText = "";
    private string _pinLabel = "置顶";
    private bool _hasConversationActions;
    private bool _isToastVisible;
    private bool _isToastError;
    private string _toastMessage = "";
    private string _workspaceLabel = "";
    private string _workspaceTooltip = "";
    private int _toastVersion;

    public MainViewModel(WorkbenchStore store, WorkbenchBus bus, DialogCoordinator dialogs)
    {
        _store = store;
        _bus = bus;
        _dialogs = dialogs;
        Home = new HomeViewModel(store, bus, dialogs);
        Records = new RecordsViewModel(store, bus, dialogs);
        Chat = new ChatViewModel(store, bus, dialogs);
        Composer = new ComposerViewModel(store, bus,
            prompt => Chat.SendMessageAsync(prompt),
            () => Chat.CancelReply());

        ShowHomeCommand = new RelayCommand(() => _bus.Navigate(AppView.Home));
        ShowRecordsCommand = new RelayCommand(() => _bus.Navigate(AppView.Records));
        NewConversationCommand = new RelayCommand(NewConversation);
        ToggleShortcutCommand = new RelayCommand(ToggleShortcut);
        QuickCaptureCommand = new RelayCommand(() => QuickCaptureRequested?.Invoke());
        OpenSettingsCommand = new AsyncRelayCommand(OpenSettingsAsync);

        WireBus();
        RefreshSettingsSummary();
        SetView(AppView.Home);
    }

    public HomeViewModel Home { get; }
    public RecordsViewModel Records { get; }
    public ChatViewModel Chat { get; }
    public ComposerViewModel Composer { get; }
    public ObservableCollection<ConversationRowViewModel> Conversations { get; } = [];

    public IRelayCommand ShowHomeCommand { get; }
    public IRelayCommand ShowRecordsCommand { get; }
    public IRelayCommand NewConversationCommand { get; }
    public IRelayCommand ToggleShortcutCommand { get; }
    public IRelayCommand QuickCaptureCommand { get; }
    public IAsyncRelayCommand OpenSettingsCommand { get; }

    public event Action? ImportRequested;
    public event Action? FocusComposerRequested;
    public event Action? QuickCaptureRequested;

    public bool IsHomeVisible => _view == AppView.Home;
    public bool IsRecordsVisible => _view == AppView.Records;
    public bool IsChatVisible => _view == AppView.Chat;
    public string TopbarTitle { get => _topbarTitle; private set => SetProperty(ref _topbarTitle, value); }
    public string RecordsNavText { get => _recordsNavText; private set => SetProperty(ref _recordsNavText, value); }
    public string ConversationCountText { get => _conversationCountText; private set => SetProperty(ref _conversationCountText, value); }
    public string ShortcutText { get => _shortcutText; private set => SetProperty(ref _shortcutText, value); }
    public string PinLabel { get => _pinLabel; private set => SetProperty(ref _pinLabel, value); }
    public bool HasConversationActions { get => _hasConversationActions; private set => SetProperty(ref _hasConversationActions, value); }
    public bool IsToastVisible { get => _isToastVisible; private set => SetProperty(ref _isToastVisible, value); }
    public bool IsToastError { get => _isToastError; private set => SetProperty(ref _isToastError, value); }
    public string ToastMessage { get => _toastMessage; private set => SetProperty(ref _toastMessage, value); }
    public string WorkspaceLabel { get => _workspaceLabel; private set => SetProperty(ref _workspaceLabel, value); }
    public string WorkspaceTooltip { get => _workspaceTooltip; private set => SetProperty(ref _workspaceTooltip, value); }

    public string ConversationSearch
    {
        get => _conversationQuery;
        set
        {
            value ??= "";
            if (SetProperty(ref _conversationQuery, value))
            {
                RefreshConversationList();
            }
        }
    }

    public void ImportTextFile(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > 2 * 1024 * 1024)
        {
            _bus.Notify("文件超过 2 MB，请拆分后再导入。", error: true);
            return;
        }

        var text = File.ReadAllText(path, Encoding.UTF8).Trim();
        if (text.Length == 0)
        {
            _bus.Notify("文件是空的，没有可导入的内容。", error: true);
            return;
        }

        var category = Records.ActiveCategory.Length > 0
            ? Records.ActiveCategory
            : WorkbenchStore.Uncategorized;
        _store.AddRecord(text, category, "导入 · " + Path.GetFileName(path));
        _bus.Notify($"已导入 1 条记录 · {Path.GetFileName(path)}");
        _bus.RecordsUpdated();
    }

    public void FocusComposer() => FocusComposerRequested?.Invoke();

    public ValueTask DisposeAsync() => Chat.DisposeAsync();

    private void WireBus()
    {
        _bus.NavigationRequested += SetView;
        _bus.OpenConversationRequested += id =>
        {
            Chat.OpenConversation(id);
            SetView(AppView.Chat);
            FocusComposerRequested?.Invoke();
        };
        _bus.RecordsChanged += OnRecordsChanged;
        _bus.ConversationsChanged += OnConversationsChanged;
        _bus.WorkChanged += UpdateComposer;
        _bus.ToastRequested += ShowToast;
        _bus.ImportRequested += () => ImportRequested?.Invoke();
        _bus.NewConversationRequested += NewConversation;
        _bus.FocusComposerRequested += () => FocusComposerRequested?.Invoke();
        _bus.QuickAskRequested += prompt =>
        {
            Composer.Input = prompt;
            Composer.SubmitNow();
        };
    }

    private void SetView(AppView view)
    {
        _view = view;
        OnPropertyChanged(nameof(IsHomeVisible));
        OnPropertyChanged(nameof(IsRecordsVisible));
        OnPropertyChanged(nameof(IsChatVisible));

        switch (view)
        {
            case AppView.Home:
                Home.Refresh();
                break;
            case AppView.Records:
                Records.Refresh();
                break;
            case AppView.Chat:
                Chat.Refresh();
                break;
        }

        RefreshSidebar();
        UpdateTopbar();
        UpdateComposer();
    }

    private void NewConversation()
    {
        Chat.NewConversation();
        SetView(AppView.Chat);
        FocusComposerRequested?.Invoke();
    }

    private void OnRecordsChanged()
    {
        RefreshSidebar();
        Composer.RefreshCategories();
    }

    private void OnConversationsChanged()
    {
        RefreshSidebar();
        UpdateTopbar();
        UpdateComposer();
    }

    private void RefreshSidebar()
    {
        RecordsNavText = $"▤  记录库   {_store.Data.Records.Count}";
        ShortcutText = _store.Data.Settings.SendWithCtrlEnter
            ? "发送方式  ·  Ctrl+Enter"
            : "发送方式  ·  Enter";
        ConversationCountText = _store.Data.Conversations.Count.ToString();
        RefreshConversationList();
    }

    private void RefreshConversationList()
    {
        Conversations.Clear();
        foreach (var conversation in _store.SearchConversations(_conversationQuery))
        {
            var active = _view == AppView.Chat && Chat.CurrentConversation()?.Id == conversation.Id;
            Conversations.Add(new ConversationRowViewModel(conversation, _bus, active));
        }
    }

    private void UpdateTopbar()
    {
        var conversation = _view == AppView.Chat ? Chat.CurrentConversation() : null;
        TopbarTitle = _view switch
        {
            AppView.Home => "工作台",
            AppView.Records => "记录库",
            _ => conversation is null
                ? "新对话"
                : $"{conversation.Title}  ·  {conversation.Messages.Count} 条消息"
        };
        HasConversationActions = _view == AppView.Chat && conversation is not null;
        PinLabel = conversation?.IsPinned == true ? "取消置顶" : "置顶";
    }

    private void UpdateComposer() => Composer.Update(_view, Chat.IsReplying);

    private void ToggleShortcut()
    {
        _store.CycleSendShortcut();
        RefreshSidebar();
        UpdateComposer();
        ShowToast(_store.Data.Settings.SendWithCtrlEnter
            ? "已切换：Ctrl+Enter 发送，Enter 换行"
            : "已切换：Enter 发送，Ctrl+Enter 换行");
    }

    private async Task OpenSettingsAsync()
    {
        if (!await _dialogs.OpenSettingsAsync())
        {
            return;
        }

        RefreshSettingsSummary();
        Chat.Refresh();
        RefreshSidebar();
        UpdateComposer();
        _bus.Notify("设置已保存");
    }

    private void RefreshSettingsSummary()
    {
        var workspace = Path.GetFullPath(WorkbenchWorkspace.Resolve(_store.Data.Settings));
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(workspace));
        WorkspaceLabel = "⌂  工作区 · " + (name.Length > 0 ? name : workspace);
        WorkspaceTooltip = workspace + "\n点击打开设置";
    }

    private void ShowToast(string message, bool error = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => ShowToast(message, error));
            return;
        }

        var version = ++_toastVersion;
        ToastMessage = message;
        IsToastError = error;
        IsToastVisible = true;
        _ = HideToastAsync(version);
    }

    private async Task HideToastAsync(int version)
    {
        await Task.Delay(2600);
        if (version == _toastVersion)
        {
            IsToastVisible = false;
        }
    }
}
