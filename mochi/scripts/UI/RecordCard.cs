using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

public partial class RecordCard : PanelContainer
{
    [Signal]
    public delegate void EditRequestedEventHandler(string id);

    [Signal]
    public delegate void DeleteRequestedEventHandler(string id);

    private RecordItem _record = null!;

    public override void _Ready()
    {
        GetNode<Button>("%EditButton").Pressed += () => EmitSignal(SignalName.EditRequested, _record.Id);
        GetNode<Button>("%DeleteButton").Pressed += () => EmitSignal(SignalName.DeleteRequested, _record.Id);
    }

    public void Bind(RecordItem record, string timeText)
    {
        _record = record;
        var content = GetNode<Label>("%ContentLabel");
        content.Text = MarkdownRenderer.PlainText(record.Content);
        content.TooltipText = record.Content;
        ThemeStyles.SetCategoryPill(GetNode<PanelContainer>("%CategoryPill"),
            GetNode<Label>("%CategoryLabel"), record.Category);
        GetNode<Label>("%TimeLabel").Text = timeText;
        GetNode<Label>("%SourceLabel").Text = "·  " + record.Source;
    }
}
