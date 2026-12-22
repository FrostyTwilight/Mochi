using System;
using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>The shared bottom composer: text, send shortcut, category and busy state.</summary>
public sealed class ComposerBar
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;
    private readonly Control _host;
    private readonly TextEdit _input;
    private readonly Button _sendButton;
    private readonly Button _stopButton;
    private readonly Label _modeLabel;
    private readonly Label _categoryCaption;
    private readonly OptionButton _categorySelect;
    private readonly Label _statusLabel;
    private readonly Label _hintLabel;
    private readonly Action<string> _sendChat;
    private readonly Action _stopWork;
    private string _category = "灵感";
    private bool _updatingCategories;
    private AppView _view = AppView.Home;
    private bool _chatBusy;

    public ComposerBar(WorkbenchStore store, WorkbenchBus bus, Control host, TextEdit input,
        Label modeLabel, Label categoryCaption, OptionButton categorySelect, Label statusLabel,
        Label hintLabel, Button stopButton, Button sendButton,
        Action<string> sendChat, Action stopWork)
    {
        _store = store;
        _bus = bus;
        _host = host;
        _input = input;
        _modeLabel = modeLabel;
        _categoryCaption = categoryCaption;
        _categorySelect = categorySelect;
        _statusLabel = statusLabel;
        _hintLabel = hintLabel;
        _stopButton = stopButton;
        _sendButton = sendButton;
        _sendChat = sendChat;
        _stopWork = stopWork;
        _sendButton.Pressed += Submit;
        _stopButton.Pressed += () => _stopWork();
        _input.GuiInput += OnInputGuiInput;
        _categorySelect.ItemSelected += OnCategorySelected;
    }

    public TextEdit Input => _input;
    public Button SendButton => _sendButton;
    public Button StopButton => _stopButton;

    public void Update(AppView view, bool chatBusy)
    {
        _view = view;
        _chatBusy = chatBusy;
        _host.Visible = view is AppView.Home or AppView.Records or AppView.Chat;
        if (!_host.Visible)
        {
            return;
        }

        var chat = view == AppView.Chat;
        var busy = chatBusy;
        _modeLabel.Text = chat ? "对话模式" : "记录模式";
        _input.PlaceholderText = chat
            ? "问点什么，DeepSeek Agent 会接着回答…"
            : "记下此刻的想法，之后可以一起整理…";
        _categoryCaption.Visible = !chat;
        _categorySelect.Visible = !chat;
        _hintLabel.Text = ShortcutHint(chat);
        _sendButton.Text = chat ? "发送" : "记下来";
        _stopButton.Visible = busy;
        _sendButton.Disabled = busy;
        _statusLabel.Text = chat
            ? busy ? "正在回复…" : "对话自动保存在本地"
            : "自动保存";
        PopulateCategories();
    }

    public void Focus() => _input.GrabFocus();

    public void SubmitNow() => Submit();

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

    private void PopulateCategories()
    {
        _updatingCategories = true;
        _categorySelect.Clear();
        foreach (var category in _store.Data.Categories)
        {
            _categorySelect.AddItem(category);
        }

        var selected = _store.Data.Categories.IndexOf(_category);
        if (selected < 0)
        {
            selected = _store.Data.Categories.IndexOf(WorkbenchStore.Uncategorized);
            selected = selected >= 0 ? selected : 0;
            _category = _store.Data.Categories[selected];
        }

        _categorySelect.Selected = selected;
        _updatingCategories = false;
    }

    private void OnCategorySelected(long index)
    {
        if (!_updatingCategories && index >= 0 && index < _store.Data.Categories.Count)
        {
            _category = _store.Data.Categories[(int)index];
        }
    }

    private void OnInputGuiInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key ||
            (key.Keycode != Key.Enter && key.Keycode != Key.KpEnter))
        {
            return;
        }

        var withCtrl = key.CtrlPressed || key.MetaPressed;
        var sendWithCtrl = _store.Data.Settings.SendWithCtrlEnter;
        if (!(sendWithCtrl ? withCtrl : !withCtrl && !key.ShiftPressed))
        {
            return;
        }

        _input.GetViewport().SetInputAsHandled();
        Callable.From(Submit).CallDeferred();
    }

    private void Submit()
    {
        if (_chatBusy)
        {
            return;
        }

        var text = _input.Text.Trim();
        if (text.Length == 0)
        {
            _bus.Notify(_view == AppView.Chat ? "先写一条消息再发送。" : "写点什么再记下。", error: true);
            return;
        }

        if (_view == AppView.Chat)
        {
            _input.Text = "";
            _sendChat(text);
            return;
        }

        _store.AddRecord(text, _category, "速记");
        _input.Text = "";
        _bus.Notify($"已记下，归入「{_category}」");
        _bus.RecordsUpdated();
        Callable.From(Focus).CallDeferred();
    }
}
