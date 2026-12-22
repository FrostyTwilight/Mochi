using Avalonia.Media;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.ViewModels;

public readonly record struct CategoryColors(IBrush Background, IBrush Foreground);

/// <summary>Stable semantic colors for category pills, matching the original workbench theme.</summary>
public static class CategoryPalette
{
    private static readonly CategoryColors LightAccent = Make("#EBF3FC", "#004E8C");
    private static readonly CategoryColors DarkAccent = Make("#12324F", "#7CC7FF");
    private static readonly CategoryColors LightAmber = Make("#FFF4CE", "#7A4E00");
    private static readonly CategoryColors DarkAmber = Make("#4A3B12", "#FFD17C");
    private static readonly CategoryColors LightPurple = Make("#F1E8FF", "#5C2E91");
    private static readonly CategoryColors DarkPurple = Make("#352A51", "#D8C5FF");
    private static readonly CategoryColors LightRose = Make("#FDE7E9", "#A4262C");
    private static readonly CategoryColors DarkRose = Make("#46212D", "#FFA6BB");
    private static readonly CategoryColors LightNeutral = Make("#F0F0F0", "#5D5D5D");
    private static readonly CategoryColors DarkNeutral = Make("#3A3A3A", "#D6D6D6");
    private static readonly CategoryColors LightTeal = Make("#E6F4F1", "#006C5B");
    private static readonly CategoryColors DarkTeal = Make("#103B39", "#73DCD4");

    public static CategoryColors ColorsFor(string category)
    {
        var dark = ThemeManager.IsDark;
        return category switch
        {
            "工作" => dark ? DarkAccent : LightAccent,
            "灵感" => dark ? DarkAmber : LightAmber,
            "学习" => dark ? DarkPurple : LightPurple,
            "生活" => dark ? DarkRose : LightRose,
            WorkbenchStore.Uncategorized => dark ? DarkNeutral : LightNeutral,
            _ => dark ? DarkTeal : LightTeal
        };
    }

    private static CategoryColors Make(string background, string foreground) =>
        new(Brush.Parse(background), Brush.Parse(foreground));
}
