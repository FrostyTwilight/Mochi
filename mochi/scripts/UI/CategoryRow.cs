using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

public partial class CategoryRow : HBoxContainer
{
    [Signal]
    public delegate void RenameRequestedEventHandler(string category);

    [Signal]
    public delegate void DeleteRequestedEventHandler(string category);

    private string _category = "";

    public override void _Ready()
    {
        GetNode<Button>("%RenameButton").Pressed += () => EmitSignal(SignalName.RenameRequested, _category);
        GetNode<Button>("%DeleteButton").Pressed += () => EmitSignal(SignalName.DeleteRequested, _category);
    }

    public void Bind(string category)
    {
        _category = category;
        ThemeStyles.SetCategoryPill(GetNode<PanelContainer>("%Pill"), GetNode<Label>("%PillLabel"), category);
        var isFixed = category == WorkbenchStore.Uncategorized;
        GetNode<Button>("%RenameButton").Visible = !isFixed;
        GetNode<Button>("%DeleteButton").Visible = !isFixed;
        GetNode<Label>("%FixedLabel").Visible = isFixed;
    }
}
