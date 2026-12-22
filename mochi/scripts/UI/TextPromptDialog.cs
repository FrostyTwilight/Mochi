using Godot;

namespace Mochi.UI;

public partial class TextPromptDialog : Control
{
    [Signal]
    public delegate void ConfirmedEventHandler(string text);

    [Signal]
    public delegate void CancelledEventHandler();

    public override void _Ready()
    {
        GetNode<Button>("%CancelButton").Pressed += Close;
        GetNode<Button>("%CloseButton").Pressed += Close;
        GetNode<Button>("%ConfirmButton").Pressed += Submit;
        GetNode<LineEdit>("%Field").TextSubmitted += _ => Submit();
    }

    public void Configure(string title, string subtitle, string initial, string placeholder, string confirmText)
    {
        GetNode<Label>("%TitleLabel").Text = title;
        var subtitleLabel = GetNode<Label>("%SubtitleLabel");
        subtitleLabel.Text = subtitle;
        subtitleLabel.Visible = !string.IsNullOrEmpty(subtitle);
        var field = GetNode<LineEdit>("%Field");
        field.Text = initial;
        field.PlaceholderText = placeholder;
        GetNode<Label>("%ErrorLabel").Visible = false;
        GetNode<Button>("%ConfirmButton").Text = confirmText;
        Visible = true;
        Callable.From(field.GrabFocus).CallDeferred();
    }

    private void Submit()
    {
        var field = GetNode<LineEdit>("%Field");
        var text = field.Text.Trim();
        if (text.Length == 0)
        {
            var error = GetNode<Label>("%ErrorLabel");
            error.Text = "名称不能为空。";
            error.Visible = true;
            return;
        }

        Visible = false;
        EmitSignal(SignalName.Confirmed, text);
    }

    private void Close()
    {
        Visible = false;
        EmitSignal(SignalName.Cancelled);
    }
}
