using Godot;

namespace Mochi.UI;

public partial class EmptyState : CenterContainer
{
    public void Configure(string symbol, string title, string detail)
    {
        GetNode<Label>("%GlyphLabel").Text = symbol;
        GetNode<Label>("%TitleLabel").Text = title;
        GetNode<Label>("%DetailLabel").Text = detail;
    }
}
