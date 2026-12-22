using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.ViewModels;

/// <summary>The shared bottom composer: text, send shortcut, category and busy state.</summary>
public sealed class ComposerViewModel : ObservableObject
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;
    private readonly Func<string, Task> _sendChat;
    private string _input = "";
    private string _category = "灵感";
    private string? _selectedCategory;
    private bool _updatingCategories;
    private AppView _view = AppView.Home;
    private bool _chatBusy;

    public ComposerViewModel(WorkbenchStore store, WorkbenchBus bus,
        Func<string, Task> sendChat, Action stopWork)
    {
        _store = store;
        _bus = bus;
        _sendChat = sendChat;
        SendCommand = new RelayCommand(Submit);
        StopCommand = new RelayCommand(stopWork);
        RefreshCategories();
    }

    public ObservableCollection<string> Categories { get; } = [];
    public IRelayCommand SendCommand { get; }
    public IRelayCommand StopCommand { get; }

    public event Action? FocusRequested;

    public string Input
    {
        get => _input;
        set => SetProperty(ref _input, value ?? "");
    }

    public string? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value) && !_updatingCategories && value is not null)
            {
                _category = value;
            }
        }
    }

    public bool IsRecordMode => _view != AppView.Chat;
    public string ModeLabel => _view == AppView.Chat ? "对话模式" : "记录模式";
    public string Placeholder => _view == AppView.Chat
        ? "问点什么，DeepSeek Agent 会接着回答…"
        : "记下此刻的想法，之后可以一起整理…";
    public string HintText => ShortcutHint(_view == AppView.Chat);
    public string SendText => _view == AppView.Chat ? "发送" : "记下来";
    public bool IsStopVisible => _view == AppView.Chat && _chatBusy;
    public bool CanSend => !_chatBusy;
    public string StatusText => _view == AppView.Chat
        ? _chatBusy ? "正在回复…" : "对话自动保存在本地"
        : "自动保存";

    public void Update(AppView view, bool chatBusy)
    {
        _view = view;
        _chatBusy = chatBusy;
        RefreshCategories();
        OnPropertyChanged(nameof(IsRecordMode));
        OnPropertyChanged(nameof(ModeLabel));
        OnPropertyChanged(nameof(Placeholder));
        OnPropertyChanged(nameof(HintText));
        OnPropertyChanged(nameof(SendText));
        OnPropertyChanged(nameof(IsStopVisible));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(StatusText));
    }

    public void SubmitNow() => Submit();

    public void RefreshCategories()
    {
        _updatingCategories = true;
        try
        {
            Categories.Clear();
            foreach (var category in _store.Data.Categories)
            {
                Categories.Add(category);
            }

            var selected = _store.Data.Categories.IndexOf(_category);
            if (selected < 0)
            {
                selected = _store.Data.Categories.IndexOf(WorkbenchStore.Uncategorized);
                selected = selected >= 0 ? selected : 0;
            }

            if (_store.Data.Categories.Count > 0)
            {
                _category = _store.Data.Categories[selected];
                SelectedCategory = _category;
            }
            else
            {
                SelectedCategory = null;
            }
        }
        finally
        {
            _updatingCategories = false;
        }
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

    private void Submit()
    {
        if (_chatBusy)
        {
            return;
        }

        var text = _input.Trim();
        if (text.Length == 0)
        {
            _bus.Notify(_view == AppView.Chat ? "先写一条消息再发送。" : "写点什么再记下。", error: true);
            return;
        }

        if (_view == AppView.Chat)
        {
            Input = "";
            _ = _sendChat(text);
            return;
        }

        _store.AddRecord(text, _category, "速记");
        Input = "";
        _bus.Notify($"已记下，归入「{_category}」");
        _bus.RecordsUpdated();
        FocusRequested?.Invoke();
    }
}
