using Godot;

namespace Mochi.UI;

public partial class ConfirmDialog : Control
{
    [Signal]
    public delegate void ConfirmedEventHandler();

    [Signal]
    public delegate void CancelledEventHandler();

    public override void _Ready()
    {
        GetNode<Button>("%CancelButton").Pressed += Cancel;
        GetNode<Button>("%CloseButton").Pressed += Cancel;
        GetNode<Button>("%ConfirmButton").Pressed += () =>
        {
            Visible = false;
            EmitSignal(SignalName.Confirmed);
        };
    }

    public void Configure(string title, string message, string confirmText, bool danger)
    {
        GetNode<Label>("%TitleLabel").Text = title;
        GetNode<Label>("%MessageLabel").Text = message;
        var confirm = GetNode<Button>("%ConfirmButton");
        confirm.Text = confirmText;
        confirm.ThemeTypeVariation = danger ? "DangerButton" : "PrimaryButton";
        Visible = true;
    }

    private void Cancel()
    {
        Visible = false;
        EmitSignal(SignalName.Cancelled);
    }
}
