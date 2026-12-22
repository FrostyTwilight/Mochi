using System.Collections.Generic;
using System.Linq;
using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

public partial class RecordEditorDialog : Control
{
    [Signal]
    public delegate void SaveRequestedEventHandler(string content, string category);

    public override void _Ready()
    {
        GetNode<Button>("%CancelButton").Pressed += Close;
        GetNode<Button>("%CloseButton").Pressed += Close;
        GetNode<Button>("%SaveButton").Pressed += Save;
    }

    public void Configure(RecordItem record, IReadOnlyList<string> categories)
    {
        var content = GetNode<TextEdit>("%ContentEdit");
        content.Text = record.Content;
        var category = GetNode<OptionButton>("%CategoryOption");
        category.Clear();
        foreach (var name in categories)
        {
            category.AddItem(name);
        }

        var index = categories.ToList().IndexOf(record.Category);
        category.Selected = index >= 0 ? index : categories.Count - 1;
        GetNode<Label>("%SourceLabel").Text =
            $"来源：{record.Source}  ·  创建于 {record.CreatedAt:yyyy-MM-dd HH:mm}";
        GetNode<Label>("%ErrorLabel").Visible = false;
        Visible = true;
        Callable.From(content.GrabFocus).CallDeferred();
    }

    private void Save()
    {
        var content = GetNode<TextEdit>("%ContentEdit").Text.Trim();
        var error = GetNode<Label>("%ErrorLabel");
        if (content.Length == 0)
        {
            error.Text = "记录内容不能为空。";
            error.Visible = true;
            return;
        }

        var category = GetNode<OptionButton>("%CategoryOption");
        var categoryName = category.GetItemText(category.Selected);
        error.Visible = false;
        Visible = false;
        EmitSignal(SignalName.SaveRequested, content, categoryName);
    }

    private void Close()
    {
        Visible = false;
    }
}
