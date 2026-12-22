using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>Maps data semantics to theme variations declared in workbench.tres.</summary>
public static class ThemeStyles
{
    public static void SetCategoryPill(PanelContainer pill, Label label, string category)
    {
        var suffix = category switch
        {
            "工作" => "Accent",
            "灵感" => "Amber",
            "学习" => "Blue",
            "生活" => "Rose",
            WorkbenchStore.Uncategorized => "Neutral",
            _ => "Purple"
        };
        pill.ThemeTypeVariation = "Pill" + suffix;
        label.ThemeTypeVariation = "LabelPill" + suffix;
        label.Text = category;
    }

    public static void SetKindPill(PanelContainer pill, Label label, ArtifactKind kind)
    {
        var suffix = kind switch
        {
            ArtifactKind.Checklist => "Accent",
            ArtifactKind.Note => "Blue",
            _ => "Amber"
        };
        pill.ThemeTypeVariation = "Pill" + suffix;
        label.ThemeTypeVariation = "LabelPill" + suffix;
        label.Text = kind.ToDisplayName();
    }

    public static string Truncate(string text, int length) =>
        text.Length <= length ? text : text[..length] + "…";
}
