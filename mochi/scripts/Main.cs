using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>
/// Binds the scene-based workbench to the local store. All layout lives in
/// res://scene/*.tscn; this class only updates text, visibility and data.
/// </summary>
public partial class Main : Control
{
    private enum WorkView
    {
        Home,
        Records,
        Chat
    }

    private const string WindowTitle = "Mochi · 思考工作台";
    private const string InstanceMutexName = @"Local\Mochi.Frontend.SingleInstance";
    private const string ViewRoot = "App/MainColumn/ContentMargin/ContentHost/";

    private static System.Threading.Mutex? _instanceMutex;
    private bool _ownsMutex;

    private WorkbenchStore _store = null!;
    private WorkView _view = WorkView.Home;

    private string? _selectedConversationId;
    private string _recordQuery = "";
    private string _recordCategory = "";
    private string _conversationQuery = "";
    private string _composerCategory = "灵感";
    private bool _updatingComposerCategory;
    private bool _isReplying;
    private CancellationTokenSource? _replyCts;

    private string? _editingRecordId;
    private Action? _confirmAction;
    private Action<string>? _promptAction;
    private bool _reopenCategoriesAfterPrompt;
    private int _toastVersion;

    private PackedScene _recordCardScene = null!;
    private PackedScene _conversationRowScene = null!;
    private PackedScene _messageBubbleScene = null!;
    private PackedScene _emptyStateScene = null!;
    private PackedScene _categoryChipScene = null!;

    private Button _homeButton = null!;
    private Button _recordsButton = null!;
    private Button _newConversationButton = null!;
    private Button _shortcutButton = null!;
    private Button _pinButton = null!;
    private Button _renameButton = null!;
    private Button _deleteConversationButton = null!;
    private Button _sendButton = null!;
    private Button _stopButton = null!;
    private LineEdit _conversationSearch = null!;
    private VBoxContainer _conversationList = null!;
    private Label _conversationCountLabel = null!;
    private Label _topbarTitle = null!;
    private PanelContainer _toast = null!;
    private Label _toastLabel = null!;

    private Label _modeLabel = null!;
    private Label _categoryCaption = null!;
    private OptionButton _categorySelect = null!;
    private Label _composerStatusLabel = null!;
    private Label _hintLabel = null!;
    private TextEdit _input = null!;

    private ConfirmDialog _confirmDialog = null!;
    private TextPromptDialog _promptDialog = null!;
    private RecordEditorDialog _recordEditorDialog = null!;
    private CategoryManagerDialog _categoryManagerDialog = null!;

    private VBoxContainer _homeView = null!;
    private Label _homeDateLabel = null!;
    private Button _homeImportButton = null!;
    private Button _homeAllRecordsButton = null!;
    private Button _homeNewChatSideButton = null!;
    private Label _homeTodayNumber = null!;
    private Label _homeAllNumber = null!;
    private Label _homeConversationNumber = null!;
    private Label _homeListTitle = null!;
    private Label _homeRecordCountLabel = null!;
    private VBoxContainer _homeRecordList = null!;
    private VBoxContainer _homeRecentConversationList = null!;

    private VBoxContainer _recordsView = null!;
    private Button _recordsImportButton = null!;
    private Button _recordsAddButton = null!;
    private LineEdit _recordSearchField = null!;
    private HFlowContainer _categoryChips = null!;
    private Button _manageCategoriesButton = null!;
    private Label _recordResultLabel = null!;
    private VBoxContainer _recordList = null!;

    private VBoxContainer _chatView = null!;
    private CenterContainer _chatEmptyPanel = null!;
    private ScrollContainer _chatScroll = null!;
    private VBoxContainer _chatMessageList = null!;
    private Button _quickPrompt1 = null!;
    private Button _quickPrompt2 = null!;
    private Button _quickPrompt3 = null!;

    // --------------------------------------------------------------- lifecycle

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

        LoadScenes();
        BindMainNodes();
        BindViewNodes();
        WireEvents();
#if DEBUG
        var smokeSize = System.Environment.GetEnvironmentVariable("MOCHI_SMOKE_SIZE");
        if (!string.IsNullOrWhiteSpace(smokeSize))
        {
            var parts = smokeSize.Split('x');
            if (parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height))
            {
                GetWindow().Size = new Vector2I(width, height);
            }
        }
#endif
        Navigate(WorkView.Home);

#if DEBUG
        if (System.Environment.GetEnvironmentVariable("MOCHI_SMOKE_TEST") == "1")
        {
            _ = RunSmokeTestAsync();
        }
#endif
    }

    public override void _ExitTree()
    {
        _replyCts?.Cancel();
        _replyCts?.Dispose();
        if (_ownsMutex && _instanceMutex is not null)
        {
            _instanceMutex.ReleaseMutex();
            _instanceMutex.Dispose();
            _instanceMutex = null;
        }
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Escape })
        {
            return;
        }

        if (_recordEditorDialog.Visible)
        {
            _recordEditorDialog.Visible = false;
            _editingRecordId = null;
            GetViewport().SetInputAsHandled();
        }
        else if (_promptDialog.Visible)
        {
            _promptDialog.Visible = false;
            OnPromptCancelled();
            GetViewport().SetInputAsHandled();
        }
        else if (_confirmDialog.Visible)
        {
            _confirmDialog.Visible = false;
            _confirmAction = null;
            GetViewport().SetInputAsHandled();
        }
        else if (_categoryManagerDialog.Visible)
        {
            _categoryManagerDialog.Visible = false;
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

    private void LoadScenes()
    {
        _recordCardScene = GD.Load<PackedScene>("res://scene/components/record_card.tscn");
        _conversationRowScene = GD.Load<PackedScene>("res://scene/components/conversation_row.tscn");
        _messageBubbleScene = GD.Load<PackedScene>("res://scene/components/message_bubble.tscn");
        _emptyStateScene = GD.Load<PackedScene>("res://scene/components/empty_state.tscn");
        _categoryChipScene = GD.Load<PackedScene>("res://scene/components/category_chip.tscn");
    }

    private T N<T>(string path) where T : Node => GetNode<T>(path);

    private T V<T>(string view, string relativePath) where T : Node =>
        GetNode<T>($"{ViewRoot}{view}/{relativePath}");

    private void BindMainNodes()
    {
        _homeButton = N<Button>("%HomeButton");
        _recordsButton = N<Button>("%RecordsButton");
        _newConversationButton = N<Button>("%NewConversationButton");
        _shortcutButton = N<Button>("%ShortcutButton");
        _pinButton = N<Button>("%PinButton");
        _renameButton = N<Button>("%RenameButton");
        _deleteConversationButton = N<Button>("%DeleteConversationButton");
        _sendButton = N<Button>("%SendButton");
        _stopButton = N<Button>("%StopButton");
        _conversationSearch = N<LineEdit>("%ConversationSearch");
        _conversationList = N<VBoxContainer>("%ConversationList");
        _conversationCountLabel = N<Label>("%ConversationCountLabel");
        _topbarTitle = N<Label>("%TopbarTitle");
        _toast = N<PanelContainer>("%Toast");
        _toastLabel = N<Label>("%ToastLabel");

        _modeLabel = N<Label>("%ModeLabel");
        _categoryCaption = N<Label>("%CategoryCaption");
        _categorySelect = N<OptionButton>("%CategoryOption");
        _composerStatusLabel = N<Label>("%ComposerStatusLabel");
        _hintLabel = N<Label>("%HintLabel");
        _input = N<TextEdit>("%ComposerInput");

        _confirmDialog = N<ConfirmDialog>("DialogLayer/ConfirmDialog");
        _promptDialog = N<TextPromptDialog>("DialogLayer/TextPromptDialog");
        _recordEditorDialog = N<RecordEditorDialog>("DialogLayer/RecordEditorDialog");
        _categoryManagerDialog = N<CategoryManagerDialog>("DialogLayer/CategoryManagerDialog");
    }

    private void BindViewNodes()
    {
        _homeView = V<VBoxContainer>("HomeView", ".");
        _homeDateLabel = V<Label>("HomeView", "Header/HeadingColumn/DateLabel");
        _homeImportButton = V<Button>("HomeView", "Header/ImportButton");
        _homeTodayNumber = V<Label>("HomeView", "Stats/TodayStat/Row/Text/TodayNumber");
        _homeAllNumber = V<Label>("HomeView", "Stats/AllStat/Row/Text/AllNumber");
        _homeConversationNumber = V<Label>("HomeView", "Stats/ConversationStat/Row/Text/ConversationNumber");
        _homeListTitle = V<Label>("HomeView", "Body/RecordsPanel/RecordsColumn/RecordsHeader/HomeListTitle");
        _homeRecordCountLabel = V<Label>("HomeView", "Body/RecordsPanel/RecordsColumn/RecordsHeader/HomeRecordCount/CountLabel");
        _homeAllRecordsButton = V<Button>("HomeView", "Body/RecordsPanel/RecordsColumn/RecordsHeader/AllRecordsButton");
        _homeRecordList = V<VBoxContainer>("HomeView", "Body/RecordsPanel/RecordsColumn/HomeRecordScroll/HomeRecordList");
        _homeNewChatSideButton = V<Button>("HomeView", "Body/SideColumn/RecentPanel/RecentColumn/RecentHeader/NewChatSideButton");
        _homeRecentConversationList = V<VBoxContainer>("HomeView", "Body/SideColumn/RecentPanel/RecentColumn/RecentConversationScroll/RecentConversationList");

        _recordsView = V<VBoxContainer>("RecordsView", ".");
        _recordsImportButton = V<Button>("RecordsView", "Header/ImportButton");
        _recordsAddButton = V<Button>("RecordsView", "Header/AddRecordButton");
        _recordSearchField = V<LineEdit>("RecordsView", "RecordSearch");
        _categoryChips = V<HFlowContainer>("RecordsView", "FilterRow/CategoryChips");
        _manageCategoriesButton = V<Button>("RecordsView", "FilterRow/ManageCategoriesButton");
        _recordResultLabel = V<Label>("RecordsView", "ResultRow/RecordResultLabel");
        _recordList = V<VBoxContainer>("RecordsView", "RecordScroll/RecordList");

        _chatView = V<VBoxContainer>("ChatView", ".");
        _chatEmptyPanel = V<CenterContainer>("ChatView", "EmptyChatPanel");
        _chatScroll = V<ScrollContainer>("ChatView", "ChatScroll");
        _chatMessageList = V<VBoxContainer>("ChatView", "ChatScroll/ChatCenter/ChatMessageList");
        _quickPrompt1 = V<Button>("ChatView", "EmptyChatPanel/Hero/Suggestions/QuickPrompt1");
        _quickPrompt2 = V<Button>("ChatView", "EmptyChatPanel/Hero/Suggestions/QuickPrompt2");
        _quickPrompt3 = V<Button>("ChatView", "EmptyChatPanel/Hero/Suggestions/QuickPrompt3");
    }

    private void WireEvents()
    {
        _newConversationButton.Pressed += OnNewConversation;
        _homeButton.Pressed += () => Navigate(WorkView.Home);
        _recordsButton.Pressed += () => Navigate(WorkView.Records);
        _conversationSearch.TextChanged += text =>
        {
            _conversationQuery = text;
            RefreshConversationList();
        };
        _shortcutButton.Pressed += OnToggleShortcut;
        _pinButton.Pressed += OnTogglePin;
        _renameButton.Pressed += OnRenameCurrentConversation;
        _deleteConversationButton.Pressed += OnDeleteCurrentConversation;

        _homeImportButton.Pressed += OpenImportDialog;
        _recordsImportButton.Pressed += OpenImportDialog;
        _homeAllRecordsButton.Pressed += () => Navigate(WorkView.Records);
        _homeNewChatSideButton.Pressed += OnNewConversation;
        _recordsAddButton.Pressed += FocusComposer;
        _manageCategoriesButton.Pressed += () => ShowCategoryManager();
        _recordSearchField.TextChanged += text =>
        {
            _recordQuery = text;
            RefreshRecordsList();
        };
        _quickPrompt1.Pressed += () => QuickAsk(_quickPrompt1.Text);
        _quickPrompt2.Pressed += () => QuickAsk(_quickPrompt2.Text);
        _quickPrompt3.Pressed += () => QuickAsk(_quickPrompt3.Text);

        _input.GuiInput += OnComposerGuiInput;
        _categorySelect.ItemSelected += OnComposerCategorySelected;
        _stopButton.Pressed += OnStopPressed;
        _sendButton.Pressed += SubmitComposer;

        _confirmDialog.Confirmed += OnConfirmAccepted;
        _confirmDialog.Cancelled += () => _confirmAction = null;
        _promptDialog.Confirmed += OnPromptAccepted;
        _promptDialog.Cancelled += OnPromptCancelled;
        _recordEditorDialog.SaveRequested += OnRecordSaveRequested;
        _categoryManagerDialog.AddRequested += OnAddCategoryRequested;
        _categoryManagerDialog.RenameRequested += OnRenameCategoryRequested;
        _categoryManagerDialog.DeleteRequested += OnDeleteCategoryRequested;
    }

    // ------------------------------------------------------------- navigation

    private void Navigate(WorkView view)
    {
        _view = view;
        ShowView();
    }

    private void ShowView()
    {
        _homeView.Visible = _view == WorkView.Home;
        _recordsView.Visible = _view == WorkView.Records;
        _chatView.Visible = _view == WorkView.Chat;

        RefreshSidebar();
        UpdateTopbar();
        UpdateComposer();
        switch (_view)
        {
            case WorkView.Home:
                RefreshHome();
                break;
            case WorkView.Records:
                RefreshCategoryChips();
                RefreshRecordsList();
                break;
            case WorkView.Chat:
                RefreshChat();
                break;
        }
    }

    private void RefreshSidebar()
    {
        _homeButton.SetPressedNoSignal(_view == WorkView.Home);
        _recordsButton.SetPressedNoSignal(_view == WorkView.Records);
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
            row.Bind(conversation, _view == WorkView.Chat && _selectedConversationId == conversation.Id);
            var conversationId = conversation.Id;
            row.Selected += id => Callable.From(() => OpenConversation(id)).CallDeferred();
        }
    }

    private void UpdateTopbar()
    {
        var conversation = _view == WorkView.Chat ? CurrentConversation() : null;
        _topbarTitle.Text = _view switch
        {
            WorkView.Home => "工作台",
            WorkView.Records => "记录库",
            _ => conversation is null
                ? "新对话"
                : $"{conversation.Title}  ·  {conversation.Messages.Count} 条消息"
        };

        _pinButton.Visible = conversation is not null;
        _renameButton.Visible = conversation is not null;
        _deleteConversationButton.Visible = conversation is not null;
        if (conversation is not null)
        {
            _pinButton.Text = conversation.IsPinned ? "取消置顶" : "置顶";
        }
    }

    private void RefreshHome()
    {
        var now = DateTimeOffset.Now;
        var today = _store.Data.Records
            .Where(r => r.CreatedAt.Date == now.Date)
            .OrderByDescending(r => r.CreatedAt)
            .ToList();
        var listed = today.Count > 0
            ? today
            : _store.Data.Records.OrderByDescending(r => r.CreatedAt).Take(6).ToList();
        _homeDateLabel.Text = $"{now:yyyy年M月d日}  ·  {WeekdayName(now.DayOfWeek)}";
        _homeTodayNumber.Text = today.Count.ToString();
        _homeAllNumber.Text = _store.Data.Records.Count.ToString();
        _homeConversationNumber.Text = _store.Data.Conversations.Count.ToString();
        _homeListTitle.Text = today.Count > 0 ? "今日记录" : "最近记录";
        _homeRecordCountLabel.Text = listed.Count.ToString();

        Clear(_homeRecordList);
        if (listed.Count == 0)
        {
            AddEmptyState(_homeRecordList, "▤", "还没有记录",
                "在下方输入框写下第一条想法，它会立即保存在本机。");
        }
        else
        {
            foreach (var record in listed)
            {
                AddRecordCard(_homeRecordList, record);
            }
        }

        Clear(_homeRecentConversationList);
        var recent = _store.SearchConversations().Take(5).ToList();
        if (recent.Count == 0)
        {
            AddEmptyState(_homeRecentConversationList, "◇", "还没有会话",
                "点击右上角的“新对话”，开始第一次对话。", compact: true);
        }
        else
        {
            foreach (var conversation in recent)
            {
                var row = _conversationRowScene.Instantiate<ConversationRow>();
                _homeRecentConversationList.AddChild(row);
                row.Bind(conversation, active: false);
                var conversationId = conversation.Id;
                row.Selected += id => Callable.From(() => OpenConversation(id)).CallDeferred();
            }
        }
    }

    private void AddRecordCard(VBoxContainer parent, RecordItem record)
    {
        var card = _recordCardScene.Instantiate<RecordCard>();
        parent.AddChild(card);
        card.Bind(record, FormatRecordTime(record.CreatedAt));
        var recordId = record.Id;
        card.EditRequested += id => ShowRecordEditor(id);
        card.DeleteRequested += id => ConfirmDeleteRecord(id);
    }

    private void AddEmptyState(Container parent, string symbol, string title, string detail, bool compact = false)
    {
        var state = _emptyStateScene.Instantiate<EmptyState>();
        parent.AddChild(state);
        state.Configure(symbol, title, detail);
        if (compact)
        {
            state.GetNode<Label>("%DetailLabel").CustomMinimumSize = new Vector2(240, 0);
            state.CustomMinimumSize = new Vector2(0, 150);
        }
    }

    private void RefreshCategoryChips()
    {
        Clear(_categoryChips);
        AddCategoryChip("", "全部", _recordCategory.Length == 0);
        foreach (var category in _store.Data.Categories)
        {
            AddCategoryChip(category, category, _recordCategory == category);
        }
    }

    private void AddCategoryChip(string category, string label, bool active)
    {
        var chip = _categoryChipScene.Instantiate<CategoryChip>();
        _categoryChips.AddChild(chip);
        chip.Bind(category, label, active);
        var captured = category;
        chip.Selected += value => Callable.From(() => ApplyRecordCategoryFilter(value)).CallDeferred();
    }

    private void ApplyRecordCategoryFilter(string category)
    {
        _recordCategory = category;
        RefreshCategoryChips();
        RefreshRecordsList();
    }

    private void RefreshRecordsList()
    {
        if (!IsInstanceValid(_recordList))
        {
            return;
        }

        Clear(_recordList);
        var records = _store.SearchRecords(_recordQuery, _recordCategory);
        _recordResultLabel.Text = records.Count == 0
            ? "没有匹配的记录"
            : $"共 {records.Count} 条记录";
        if (records.Count == 0)
        {
            AddEmptyState(_recordList, "▤", "没有匹配的记录",
                _store.Data.Records.Count == 0
                    ? "在下方输入框写下第一条想法，或从文本文件导入。"
                    : "换一个关键词或分类试试，已有的记录仍然会显示在这里。");
            return;
        }

        foreach (var record in records)
        {
            AddRecordCard(_recordList, record);
        }
    }

    private void RefreshDataViews()
    {
        RefreshHome();
        RefreshCategoryChips();
        RefreshRecordsList();
        UpdateComposer();
    }

    private void RefreshChat()
    {
        var conversation = CurrentConversation();
        var hasMessages = conversation is not null && conversation.Messages.Count > 0;
        _chatEmptyPanel.Visible = !hasMessages;
        _chatScroll.Visible = hasMessages;
        Clear(_chatMessageList);
        if (!hasMessages)
        {
            UpdateTopbar();
            return;
        }

        foreach (var message in conversation!.Messages)
        {
            var bubble = _messageBubbleScene.Instantiate<MessageBubble>();
            _chatMessageList.AddChild(bubble);
            bubble.Bind(message);
        }

        UpdateTopbar();
        Callable.From(ScrollChatToBottom).CallDeferred();
    }

    private async void ScrollChatToBottom()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!IsInstanceValid(_chatScroll))
        {
            return;
        }

        var scrollbar = _chatScroll.GetVScrollBar();
        scrollbar.Value = scrollbar.MaxValue;
    }

    // --------------------------------------------------------------- composer

    private void UpdateComposer()
    {
        var chat = _view == WorkView.Chat;
        _modeLabel.Text = chat ? "对话模式" : "记录模式";
        _input.PlaceholderText = chat
            ? "问点什么，或者让我结合相关记录整理一下…"
            : "记下此刻的想法，之后可以一起整理…";
        _categoryCaption.Visible = !chat;
        _categorySelect.Visible = !chat;
        _hintLabel.Text = ShortcutHint(chat);
        _sendButton.Text = chat ? "发送" : "记下来";
        _sendButton.TooltipText = chat
            ? "发送当前消息；回复过程中可以随时停止"
            : "保存为一条碎片记录，写入本地";
        _stopButton.Visible = _isReplying;
        _sendButton.Disabled = _isReplying;
        _composerStatusLabel.Text = chat
            ? (_isReplying ? "正在回复…" : "对话自动保存在本地")
            : "自动保存";
        PopulateComposerCategories();
    }

    private string ShortcutHint(bool chat)
    {
        var sendWithCtrl = _store.Data.Settings.SendWithCtrlEnter;
        if (chat)
        {
            return sendWithCtrl
                ? "Ctrl+Enter 发送  ·  Enter 换行  ·  可随时停止"
                : "Enter 发送  ·  Ctrl+Enter 换行  ·  可随时停止";
        }

        return sendWithCtrl
            ? "Ctrl+Enter 记下  ·  Enter 换行"
            : "Enter 记下  ·  Ctrl+Enter 换行";
    }

    private void PopulateComposerCategories()
    {
        _updatingComposerCategory = true;
        _categorySelect.Clear();
        foreach (var category in _store.Data.Categories)
        {
            _categorySelect.AddItem(category);
        }

        var selected = _store.Data.Categories.IndexOf(_composerCategory);
        if (selected < 0)
        {
            selected = _store.Data.Categories.IndexOf(WorkbenchStore.Uncategorized);
            if (selected < 0)
            {
                selected = 0;
            }

            _composerCategory = _store.Data.Categories[selected];
        }

        _categorySelect.Selected = selected;
        _updatingComposerCategory = false;
    }

    private void OnComposerCategorySelected(long index)
    {
        if (_updatingComposerCategory || index < 0 || index >= _store.Data.Categories.Count)
        {
            return;
        }

        _composerCategory = _store.Data.Categories[(int)index];
    }

    private void OnToggleShortcut()
    {
        _store.CycleSendShortcut();
        RefreshSidebar();
        UpdateComposer();
        ShowToast(_store.Data.Settings.SendWithCtrlEnter
            ? "已切换：Ctrl+Enter 发送，Enter 换行"
            : "已切换：Enter 发送，Ctrl+Enter 换行");
    }

    private void OnComposerGuiInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key)
        {
            return;
        }

        if (key.Keycode != Key.Enter && key.Keycode != Key.KpEnter)
        {
            return;
        }

        var withCtrl = key.CtrlPressed || key.MetaPressed;
        var shift = key.ShiftPressed;
        var shouldSend = _store.Data.Settings.SendWithCtrlEnter
            ? withCtrl
            : !withCtrl && !shift;
        if (!shouldSend)
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        Callable.From(SubmitComposer).CallDeferred();
    }

    private void SubmitComposer()
    {
        if (_isReplying)
        {
            return;
        }

        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            ShowToast(_view == WorkView.Chat ? "先写一条消息再发送。" : "写点什么再记下。", error: true);
            return;
        }

        if (_view == WorkView.Chat)
        {
            _input.Text = "";
            _ = SendChatAsync(text);
            return;
        }

        _store.AddRecord(text, _composerCategory, "速记");
        _input.Text = "";
        ShowToast($"已记下，归入「{_composerCategory}」");
        RefreshDataViews();
        Callable.From(FocusComposer).CallDeferred();
    }

    private void QuickAsk(string prompt)
    {
        _input.Text = prompt;
        SubmitComposer();
    }

    private void FocusComposer()
    {
        if (IsInstanceValid(_input) && _sendButton.IsVisibleInTree())
        {
            _input.GrabFocus();
        }
    }

    private void OnStopPressed()
    {
        _replyCts?.Cancel();
    }

    // -------------------------------------------------------------------- chat

    private Conversation? CurrentConversation()
    {
        if (_selectedConversationId is null)
        {
            return null;
        }

        return _store.Data.Conversations.FirstOrDefault(c => c.Id == _selectedConversationId);
    }

    private void OpenConversation(string id)
    {
        if (_store.Data.Conversations.All(c => c.Id != id))
        {
            ShowToast("找不到这个会话。", error: true);
            return;
        }

        if (_selectedConversationId != id)
        {
            _replyCts?.Cancel();
        }

        _selectedConversationId = id;
        Navigate(WorkView.Chat);
        Callable.From(FocusComposer).CallDeferred();
    }

    private void OnNewConversation()
    {
        var current = CurrentConversation();
        Conversation conversation;
        if (current is not null && current.Messages.Count == 0 && current.Title == "新对话")
        {
            conversation = current;
        }
        else
        {
            var reuse = _store.Data.Conversations
                .Where(c => c.Messages.Count == 0 && c.Title == "新对话")
                .OrderByDescending(c => c.UpdatedAt)
                .FirstOrDefault();
            conversation = reuse ?? _store.CreateConversation();
        }

        _selectedConversationId = conversation.Id;
        Navigate(WorkView.Chat);
        Callable.From(FocusComposer).CallDeferred();
    }

    private async Task SendChatAsync(string prompt)
    {
        var conversation = CurrentConversation() ?? _store.CreateConversation();
        _selectedConversationId = conversation.Id;
        _store.AddMessage(conversation.Id, "user", prompt, "local");
        _isReplying = true;
        _replyCts?.Dispose();
        _replyCts = new CancellationTokenSource();
        ShowView();

        try
        {
            await Task.Delay(420, _replyCts.Token);
            var reply = LocalReplyGenerator.Create(prompt, _store.Data.Records, DateTimeOffset.Now);
            if (_replyCts.IsCancellationRequested ||
                _store.Data.Conversations.All(c => c.Id != conversation.Id))
            {
                return;
            }

            _store.AddMessage(conversation.Id, "assistant", reply.Content, "local");
        }
        catch (OperationCanceledException)
        {
            if (_store.Data.Conversations.Any(c => c.Id == conversation.Id))
            {
                _store.AddMessage(conversation.Id, "assistant",
                    "已停止这次回复。你可以补充信息后重新发送。", "local");
            }
        }
        finally
        {
            _isReplying = false;
            _replyCts?.Dispose();
            _replyCts = null;
            if (_view == WorkView.Chat && _selectedConversationId == conversation.Id)
            {
                ShowView();
            }
            else
            {
                RefreshSidebar();
                UpdateComposer();
                if (_view == WorkView.Home)
                {
                    RefreshHome();
                }
            }
        }
    }

    private void OnTogglePin()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        _store.TogglePinConversation(conversation.Id);
        RefreshSidebar();
        UpdateTopbar();
        ShowToast(conversation.IsPinned ? "会话已置顶" : "已取消置顶");
    }

    private void OnRenameCurrentConversation()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        var conversationId = conversation.Id;
        _reopenCategoriesAfterPrompt = false;
        _promptAction = text =>
        {
            _store.RenameConversation(conversationId, text);
            RefreshSidebar();
            UpdateTopbar();
            ShowToast("会话已重命名");
        };
        _promptDialog.Configure("重命名会话", "", conversation.Title, "会话名称", "保存名称");
    }

    private void OnDeleteCurrentConversation()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        var conversationId = conversation.Id;
        var messageCount = conversation.Messages.Count;
        ShowConfirm("销毁这个会话？",
            $"“{conversation.Title}”里的 {messageCount} 条消息将被永久删除。\n\n已经保存的原始记录不会受到影响。",
            "删除会话", danger: true, () =>
            {
                _replyCts?.Cancel();
                _store.DeleteConversation(conversationId);
                _selectedConversationId = _store.SearchConversations().FirstOrDefault()?.Id;
                if (_selectedConversationId is null)
                {
                    Navigate(WorkView.Home);
                }
                else
                {
                    ShowView();
                }

                ShowToast("会话已销毁");
            });
    }

    // ------------------------------------------------------- records/categories

    private void ShowRecordEditor(string id)
    {
        var record = _store.Data.Records.FirstOrDefault(r => r.Id == id);
        if (record is null)
        {
            return;
        }

        _editingRecordId = id;
        _recordEditorDialog.Configure(record, _store.Data.Categories);
    }

    private void OnRecordSaveRequested(string content, string category)
    {
        if (_editingRecordId is null)
        {
            return;
        }

        _store.UpdateRecord(_editingRecordId, content, category);
        _editingRecordId = null;
        ShowToast("记录已更新");
        RefreshDataViews();
    }

    private void ConfirmDeleteRecord(string id)
    {
        var record = _store.Data.Records.FirstOrDefault(r => r.Id == id);
        if (record is null)
        {
            return;
        }

        var preview = record.Content.Length > 70 ? record.Content[..70] + "…" : record.Content;
        ShowConfirm("删除这条记录？", $"“{preview}”\n\n删除后无法恢复。", "删除记录", danger: true, () =>
        {
            _store.DeleteRecord(id);
            ShowToast("记录已删除");
            RefreshDataViews();
        });
    }

    private void ShowCategoryManager(string? error = null)
    {
        _categoryManagerDialog.Bind(_store.Data.Categories, error);
        _categoryManagerDialog.Visible = true;
    }

    private void OnAddCategoryRequested(string name)
    {
        name = name.Trim();
        if (_store.Data.Categories.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            _categoryManagerDialog.SetError($"分类“{name}”已经存在。");
            return;
        }

        _store.AddCategory(name);
        _categoryManagerDialog.ClearField();
        _categoryManagerDialog.Bind(_store.Data.Categories);
        RefreshDataViews();
        ShowToast($"已添加分类「{name}」");
    }

    private void OnRenameCategoryRequested(string category)
    {
        _reopenCategoriesAfterPrompt = true;
        _promptAction = text =>
        {
            var newName = text.Trim();
            if (newName == category)
            {
                return;
            }

            if (_store.Data.Categories.Contains(newName, StringComparer.OrdinalIgnoreCase))
            {
                ShowToast($"分类“{newName}”已经存在。", error: true);
                return;
            }

            _store.RenameCategory(category, newName);
            if (_recordCategory == category)
            {
                _recordCategory = newName;
            }

            if (_composerCategory == category)
            {
                _composerCategory = newName;
            }

            RefreshDataViews();
            ShowToast("分类已重命名");
        };
        _promptDialog.Configure("重命名分类", "", category, "分类名称", "重命名");
    }

    private void OnDeleteCategoryRequested(string category)
    {
        ShowConfirm("删除分类？",
            $"删除“{category}”后，该分类下的记录会移入“{WorkbenchStore.Uncategorized}”，记录本身不会被删除。",
            "删除分类", danger: true, () =>
            {
                _store.DeleteCategory(category);
                if (_recordCategory == category)
                {
                    _recordCategory = "";
                }

                if (_composerCategory == category)
                {
                    _composerCategory = WorkbenchStore.Uncategorized;
                }

                RefreshDataViews();
                _categoryManagerDialog.Bind(_store.Data.Categories);
                _categoryManagerDialog.Visible = true;
                ShowToast("分类已删除，记录已移入未分类");
            });
    }

    // ----------------------------------------------------------------- dialogs

    private void ShowConfirm(string title, string message, string confirmText, bool danger, Action action)
    {
        _confirmAction = action;
        _confirmDialog.Configure(title, message, confirmText, danger);
    }

    private void OnConfirmAccepted()
    {
        var action = _confirmAction;
        _confirmAction = null;
        action?.Invoke();
    }

    private void OnPromptAccepted(string text)
    {
        var action = _promptAction;
        _promptAction = null;
        var reopenCategories = _reopenCategoriesAfterPrompt;
        _reopenCategoriesAfterPrompt = false;
        action?.Invoke(text);
        if (reopenCategories)
        {
            _categoryManagerDialog.Bind(_store.Data.Categories);
            _categoryManagerDialog.Visible = true;
        }
    }

    private void OnPromptCancelled()
    {
        _promptAction = null;
        if (_reopenCategoriesAfterPrompt)
        {
            _reopenCategoriesAfterPrompt = false;
            _categoryManagerDialog.Visible = true;
        }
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

    // ------------------------------------------------------------------ import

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

        var category = _recordCategory.Length > 0 ? _recordCategory : WorkbenchStore.Uncategorized;
        _store.AddRecord(text, category, "导入 · " + Path.GetFileName(path));
        ShowToast($"已导入 1 条记录 · {Path.GetFileName(path)}");
        RefreshDataViews();
    }

    // ---------------------------------------------------------------- helpers

    private static void Clear(Node container)
    {
        foreach (var child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static string FormatRecordTime(DateTimeOffset value)
    {
        var now = DateTimeOffset.Now;
        if (value.Date == now.Date)
        {
            return $"今天 {value:HH:mm}";
        }

        return value.Year == now.Year
            ? value.ToString("MM月dd日 HH:mm")
            : value.ToString("yyyy年M月d日 HH:mm");
    }

    private static string WeekdayName(DayOfWeek day) => "星期" + "日一二三四五六"[(int)day];

#if DEBUG
    // Developer-only smoke check. It drives the real scene buttons and checks
    // the local store result; see docs/frontend.md for the launch command.
    private async Task RunSmokeTestAsync()
    {
        var directory = System.Environment.GetEnvironmentVariable("MOCHI_SMOKE_DIR");
        if (string.IsNullOrWhiteSpace(directory))
        {
            directory = Path.Combine(ProjectSettings.GlobalizePath("user://"), "smoke");
        }

        Directory.CreateDirectory(directory);
        try
        {
            await FramesAsync(3);
            SaveSmokeShot(directory, "01-home.png");

            var recordsBefore = _store.Data.Records.Count;
            _composerCategory = "工作";
            _input.Text = "需要补充一份周末补货的对照表，并约设计师过一遍首页原型。";
            Press(_sendButton);
            await FrameAsync();
            CheckSmoke(_store.Data.Records.Count == recordsBefore + 1, "composer adds a record");
            CheckSmoke(_input.Text.Length == 0, "composer clears after a save");

            var created = _store.Data.Records[^1];
            ShowRecordEditor(created.Id);
            await FrameAsync();
            _recordEditorDialog.GetNode<TextEdit>("%ContentEdit").Text += "（已校对）";
            Press(_recordEditorDialog.GetNode<Button>("%SaveButton"));
            await FrameAsync();
            CheckSmoke(_store.Data.Records[^1].Content.EndsWith("（已校对）", StringComparison.Ordinal),
                "record editor saves");
            SaveSmokeShot(directory, "02-home-after-save.png");

            Press(_homeAllRecordsButton);
            await FramesAsync(2);
            CheckSmoke(_view == WorkView.Records, "navigate to records");
            _recordSearchField.Text = "库存";
            _recordQuery = "库存";
            RefreshRecordsList();
            await FramesAsync(2);
            CheckSmoke(_recordList.GetChildCount() > 0, "record search returns matches");
            SaveSmokeShot(directory, "03-records-search.png");

            ShowCategoryManager();
            await FrameAsync();
            _categoryManagerDialog.GetNode<LineEdit>("%NewCategoryField").Text = "项目";
            Press(_categoryManagerDialog.GetNode<Button>("%AddButton"));
            await FramesAsync(2);
            CheckSmoke(_store.Data.Categories.Contains("项目"), "category add");
            OnRenameCategoryRequested("项目");
            await FrameAsync();
            _promptDialog.GetNode<LineEdit>("%Field").Text = "实验项目";
            Press(_promptDialog.GetNode<Button>("%ConfirmButton"));
            await FramesAsync(2);
            CheckSmoke(_store.Data.Categories.Contains("实验项目") && !_store.Data.Categories.Contains("项目"),
                "category rename");
            CheckSmoke(_categoryManagerDialog.Visible, "category manager returns after rename");
            OnDeleteCategoryRequested("实验项目");
            await FrameAsync();
            Press(_confirmDialog.GetNode<Button>("%ConfirmButton"));
            await FramesAsync(2);
            CheckSmoke(!_store.Data.Categories.Contains("实验项目"), "category delete");
            CheckSmoke(_categoryManagerDialog.Visible, "category manager remains after delete");
            SaveSmokeShot(directory, "04-categories-dialog.png");
            Press(_categoryManagerDialog.GetNode<Button>("%DoneButton"));
            await FrameAsync();
            SaveSmokeShot(directory, "04-categories.png");

            _homeButton.EmitSignal(BaseButton.SignalName.Pressed);
            await FramesAsync(2);
            await FrameAsync();
            CheckSmoke(_homeButton.ButtonPressed, "navigate home");

            Press(_newConversationButton);
            await FramesAsync(2);
            _input.Text = "帮我整理今天的记录，给我一份行动清单。";
            Press(_sendButton);
            await FrameAsync();
            await WaitForSmokeAsync(() => !_isReplying && CurrentConversation()?.Messages.Count >= 2, 6);
            await FramesAsync(3);
            var conversation = CurrentConversation();
            CheckSmoke(conversation?.Messages.Any(m => m.Role == "assistant") == true,
                "chat produces an assistant reply");
            SaveSmokeShot(directory, "05-chat.png");

            _input.Text = "再帮我整理一次";
            Press(_sendButton);
            await Task.Delay(80);
            Press(_stopButton);
            await WaitForSmokeAsync(() => !_isReplying, 4);
            await FramesAsync(2);
            CheckSmoke(CurrentConversation()?.Messages[^1].Content.Contains("已停止", StringComparison.Ordinal) == true,
                "stop interrupts a reply");

            var conversationId = CurrentConversation()!.Id;
            OnRenameCurrentConversation();
            await FrameAsync();
            _promptDialog.GetNode<LineEdit>("%Field").Text = "咖啡店库存验证";
            Press(_promptDialog.GetNode<Button>("%ConfirmButton"));
            await FramesAsync(2);
            CheckSmoke(_store.FindConversation(conversationId).Title == "咖啡店库存验证", "conversation rename");
            Press(_pinButton);
            await FramesAsync(2);
            CheckSmoke(_store.FindConversation(conversationId).IsPinned, "conversation pin");
            SaveSmokeShot(directory, "06-chat-renamed.png");

            var shortcutBefore = _store.Data.Settings.SendWithCtrlEnter;
            Press(_shortcutButton);
            CheckSmoke(_store.Data.Settings.SendWithCtrlEnter != shortcutBefore, "send shortcut toggles");
            Press(_shortcutButton);
            CheckSmoke(_store.Data.Settings.SendWithCtrlEnter == shortcutBefore, "send shortcut toggles back");

            OnDeleteCurrentConversation();
            await FrameAsync();
            Press(_confirmDialog.GetNode<Button>("%ConfirmButton"));
            await FramesAsync(2);
            CheckSmoke(_store.Data.Conversations.All(c => c.Id != conversationId), "conversation delete");
            SaveSmokeShot(directory, "07-after-delete.png");

            GD.Print("MOCHI_SMOKE_OK " + directory);
            GetTree().Quit(0);
        }
        catch (Exception exception)
        {
            GD.PrintErr("MOCHI_SMOKE_FAIL " + exception);
            GetTree().Quit(1);
        }
    }

    private static void Press(BaseButton button) =>
        button.EmitSignal(BaseButton.SignalName.Pressed);

    private static void CheckSmoke(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Smoke check failed: " + message);
        }
    }

    private async Task FrameAsync() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    private async Task FramesAsync(int count)
    {
        for (var index = 0; index < count; index++)
        {
            await FrameAsync();
        }
    }

    private async Task WaitForSmokeAsync(Func<bool> condition, double timeoutSeconds)
    {
        var started = Time.GetTicksMsec();
        while (!condition())
        {
            if (Time.GetTicksMsec() - started > timeoutSeconds * 1000)
            {
                throw new TimeoutException("Smoke wait timed out.");
            }

            await ToSignal(GetTree().CreateTimer(0.1), SceneTreeTimer.SignalName.Timeout);
        }
    }

    private void SaveSmokeShot(string directory, string fileName)
    {
        var image = GetViewport().GetTexture().GetImage();
        var error = image.SavePng(Path.Combine(directory, fileName));
        if (error != Error.Ok)
        {
            throw new IOException($"Could not save smoke screenshot {fileName}: {error}");
        }
    }
#endif
}
