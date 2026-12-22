using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

public partial class ConversationRow : Button
{
    [Signal]
    public delegate void SelectedEventHandler(string id);

    private string _conversationId = "";

    public override void _Ready()
    {
        Pressed += () => EmitSignal(SignalName.Selected, _conversationId);
    }

    public void Bind(Conversation conversation, bool active)
    {
        _conversationId = conversation.Id;
        Text = (conversation.IsPinned ? "●  " : "") + conversation.Title;
        SetPressedNoSignal(active);
        TooltipText = $"{conversation.Title}\n{conversation.Messages.Count} 条消息 · {conversation.UpdatedAt:MM-dd HH:mm}";
    }
}
