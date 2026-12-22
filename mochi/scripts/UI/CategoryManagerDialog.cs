using System.Collections.Generic;
using Godot;

namespace Mochi.UI;

public partial class CategoryManagerDialog : Control
{
    [Signal]
    public delegate void AddRequestedEventHandler(string name);

    [Signal]
    public delegate void RenameRequestedEventHandler(string category);

    [Signal]
    public delegate void DeleteRequestedEventHandler(string category);

    private PackedScene _rowScene = null!;

    public override void _Ready()
    {
        _rowScene = GD.Load<PackedScene>("res://scene/components/category_row.tscn");
        GetNode<Button>("%AddButton").Pressed += SubmitAdd;
        GetNode<Button>("%DoneButton").Pressed += Close;
        GetNode<Button>("%CloseButton").Pressed += Close;
        GetNode<LineEdit>("%NewCategoryField").TextSubmitted += _ => SubmitAdd();
    }

    public void Bind(IReadOnlyList<string> categories, string? error = null)
    {
        var list = GetNode<VBoxContainer>("%CategoryList");
        foreach (var child in list.GetChildren())
        {
            list.RemoveChild(child);
            child.QueueFree();
        }

        foreach (var category in categories)
        {
            var row = _rowScene.Instantiate<CategoryRow>();
            list.AddChild(row);
            row.Bind(category);
            row.RenameRequested += value => EmitSignal(SignalName.RenameRequested, value);
            row.DeleteRequested += value => EmitSignal(SignalName.DeleteRequested, value);
        }

        SetError(error);
    }

    public void ClearField() => GetNode<LineEdit>("%NewCategoryField").Text = "";

    public void SetError(string? error)
    {
        var label = GetNode<Label>("%ErrorLabel");
        label.Text = error ?? "";
        label.Visible = !string.IsNullOrEmpty(error);
    }

    private void SubmitAdd()
    {
        var field = GetNode<LineEdit>("%NewCategoryField");
        var name = field.Text.Trim();
        if (name.Length == 0)
        {
            SetError("请输入分类名称。");
            return;
        }

        EmitSignal(SignalName.AddRequested, name);
    }

    private void Close() => Visible = false;
}
