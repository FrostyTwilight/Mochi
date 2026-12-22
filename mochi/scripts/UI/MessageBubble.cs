using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

public partial class MessageBubble : HBoxContainer
{
    public void Bind(ChatMessage message)
    {
        var user = message.Role == "user";
        var leading = GetNode<Control>("%LeadingSpacer");
        var trailing = GetNode<Control>("%TrailingSpacer");
        var bubble = GetNode<PanelContainer>("%Bubble");
        leading.Visible = user;
        trailing.Visible = !user;
        bubble.ThemeTypeVariation = user ? "UserBubble" : "AssistantBubble";
        if (user)
        {
            leading.SizeFlagsStretchRatio = 0.28f;
            bubble.SizeFlagsStretchRatio = 0.72f;
        }
        else
        {
            bubble.SizeFlagsStretchRatio = 0.8f;
            trailing.SizeFlagsStretchRatio = 0.2f;
        }

        var role = GetNode<Label>("%RoleLabel");
        role.Text = user ? "你" : "Mochi";
        role.ThemeTypeVariation = user ? "LabelUserRole" : "LabelRole";
        var originPill = GetNode<PanelContainer>("%OriginPill");
        originPill.Visible = !user;
        if (!user)
        {
            GetNode<Label>("%OriginLabel").Text = message.Origin == "deepseek" ? "DeepSeek Agent" : "本地说明";
        }

        var body = GetNode<RichTextLabel>("%Body");
        body.ThemeTypeVariation = user ? "UserBubbleText" : "BubbleRichText";
        body.Text = user
            ? MarkdownRenderer.Escape(message.Content)
            : MarkdownRenderer.ToBbcode(message.Content);
        var time = GetNode<Label>("%TimeLabel");
        time.Text = message.CreatedAt.ToString("HH:mm");
        time.ThemeTypeVariation = user ? "LabelTimeUser" : "LabelTime";
    }
}
