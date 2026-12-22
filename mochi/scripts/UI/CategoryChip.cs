using System;
using Godot;

namespace Mochi.UI;

public partial class CategoryChip : Button
{
    [Signal]
    public delegate void SelectedEventHandler(string category);

    private string _category = "";

    public override void _Ready()
    {
        Pressed += () => EmitSignal(SignalName.Selected, _category);
    }

    public void Bind(string category, string label, bool active)
    {
        _category = category;
        Text = label;
        SetPressedNoSignal(active);
    }
}
