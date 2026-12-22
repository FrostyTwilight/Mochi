using Avalonia.Media;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.ViewModels;

public readonly record struct CategoryColors(IBrush Background, IBrush Foreground);

/// <summary>Stable semantic colors for category pills, matching the original workbench theme.</summary>
public static class CategoryPalette
{
    private static readonly CategoryColors Accent = Make("#EBF3FC", "#004E8C");
    private static readonly CategoryColors Amber = Make("#FFF4CE", "#7A4E00");
    private static readonly CategoryColors Blue = Make("#F1E8FF", "#5C2E91");
    private static readonly CategoryColors Rose = Make("#FDE7E9", "#A4262C");
    private static readonly CategoryColors Neutral = Make("#F0F0F0", "#5D5D5D");
    private static readonly CategoryColors Purple = Make("#E6F4F1", "#006C5B");

    public static CategoryColors ColorsFor(string category) => category switch
    {
        "工作" => Accent,
        "灵感" => Amber,
        "学习" => Blue,
        "生活" => Rose,
        WorkbenchStore.Uncategorized => Neutral,
        _ => Purple
    };

    private static CategoryColors Make(string background, string foreground) =>
        new(Brush.Parse(background), Brush.Parse(foreground));
}
