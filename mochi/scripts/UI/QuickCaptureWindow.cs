using System;
using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>An always-on-top capture window that shares the same store and process.</summary>
public partial class QuickCaptureWindow : Window
{
    [Signal]
    public delegate void RecordSavedEventHandler();

    private WorkbenchStore _store = null!;

    public override void _Ready()
    {
        CloseRequested += Hide;
        GetNode<Button>("%CloseButton").Pressed += Hide;
        GetNode<Button>("%SaveButton").Pressed += Save;
        GetNode<TextEdit>("%CaptureEdit").GuiInput += OnEditGuiInput;
    }

    public void Configure(WorkbenchStore store) => _store = store;

    public void OpenWindow()
    {
        var option = GetNode<OptionButton>("%CategoryOption");
        option.Clear();
        foreach (var category in _store.Data.Categories)
        {
            option.AddItem(category);
        }

        var preferred = _store.Data.Categories.IndexOf("灵感");
        option.Selected = preferred >= 0 ? preferred : 0;
        var edit = GetNode<TextEdit>("%CaptureEdit");
        edit.Text = "";
        var status = GetNode<Label>("%StatusLabel");
        status.ThemeTypeVariation = "LabelTiny";
        status.Text = "记录保存在本机 · Ctrl+Enter 收下";
        Size = new Vector2I(480, 370);
        var parent = GetTree().Root;
        Position = new Vector2I(
            parent.Position.X + (parent.Size.X - Size.X) / 2,
            parent.Position.Y + (parent.Size.Y - Size.Y) / 2);
        Show();
        Callable.From(edit.GrabFocus).CallDeferred();
    }

    private void OnEditGuiInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false, Keycode: Key.Enter } key ||
            !(key.CtrlPressed || key.MetaPressed))
        {
            return;
        }

        GetViewport().SetInputAsHandled();
        Save();
    }

    private void Save()
    {
        var edit = GetNode<TextEdit>("%CaptureEdit");
        var status = GetNode<Label>("%StatusLabel");
        var text = edit.Text.Trim();
        if (text.Length == 0)
        {
            status.ThemeTypeVariation = "LabelError";
            status.Text = "写点什么再收下。";
            return;
        }

        var option = GetNode<OptionButton>("%CategoryOption");
        var category = option.GetItemText(option.Selected);
        _store.AddRecord(text, category, "速记悬窗");
        edit.Text = "";
        status.ThemeTypeVariation = "LabelTiny";
        status.Text = $"已收下 · {DateTimeOffset.Now:HH:mm} · 可以继续记下一条";
        EmitSignal(SignalName.RecordSaved);
        Callable.From(edit.GrabFocus).CallDeferred();
    }
}
