using Avalonia.Media;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.ViewModels;

public readonly record struct CategoryColors(IBrush Background, IBrush Foreground);

/// <summary>Stable semantic colors for category pills, matching the original workbench theme.</summary>
public static class CategoryPalette
{
    private static readonly CategoryColors Accent = Make("#FFE8A3", "#805600");
    private static readonly CategoryColors Amber = Make("#FFD9B0", "#8A4A1B");
    private static readonly CategoryColors Blue = Make("#D8ECFF", "#2F5F8F");
    private static readonly CategoryColors Rose = Make("#FFD9DD", "#9A3F52");
    private static readonly CategoryColors Neutral = Make("#EFE5CD", "#806E55");
    private static readonly CategoryColors Purple = Make("#EADCFB", "#6B4A9E");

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
