using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.Services;

/// <summary>Applies the persisted Fluent appearance mode and accent palette at runtime.</summary>
public static class ThemeManager
{
    private sealed record AccentColors(
        string Accent,
        string Hover,
        string Pressed,
        string Soft,
        string Text,
        string Foreground);

    private static readonly IReadOnlyDictionary<AppAccent, (AccentColors Light, AccentColors Dark)> Palettes =
        new Dictionary<AppAccent, (AccentColors Light, AccentColors Dark)>
        {
            [AppAccent.Blue] = (
                new("#0067C0", "#1975C5", "#005A9E", "#E8F3FC", "#005A9E", "#FFFFFF"),
                new("#60CDFF", "#7BD4FF", "#4AB8EB", "#12324F", "#6CB8F6", "#001A33")),
            [AppAccent.Teal] = (
                new("#02777A", "#038B8F", "#026367", "#E0F5F3", "#00666A", "#FFFFFF"),
                new("#4DD0C8", "#6ADBD4", "#32B5AD", "#103B39", "#73DCD4", "#00211D")),
            [AppAccent.Amber] = (
                new("#A85F00", "#BC6C00", "#8C4E00", "#FFF4CE", "#7A4E00", "#FFFFFF"),
                new("#FFC65C", "#FFD27D", "#E9B54A", "#4A3A1F", "#FFD17C", "#2D1D00")),
            [AppAccent.Purple] = (
                new("#6F49BD", "#805BD0", "#5C3AA5", "#F1E8FF", "#5C2E91", "#FFFFFF"),
                new("#C7ABFF", "#D4BFFF", "#B598F0", "#352A51", "#D8C5FF", "#1E103A")),
            [AppAccent.Rose] = (
                new("#B83A60", "#CC4A72", "#9E2F50", "#FDE7EE", "#972B4D", "#FFFFFF"),
                new("#FF8BA7", "#FFA0B8", "#E47691", "#46212D", "#FFA6BB", "#3A0A18"))
        };

    public static event Action? Changed;

    public static bool IsDark => Application.Current?.ActualThemeVariant == ThemeVariant.Dark;

    public static void Apply(WorkbenchSettings settings)
    {
        if (Application.Current is null)
        {
            return;
        }

        Application.Current.RequestedThemeVariant = settings.Theme switch
        {
            AppThemeMode.Light => ThemeVariant.Light,
            AppThemeMode.Dark => ThemeVariant.Dark,
            AppThemeMode.System => ThemeVariant.Default,
            _ => throw new ArgumentOutOfRangeException(nameof(settings.Theme))
        };

        if (Application.Current.Resources is not ResourceDictionary resources)
        {
            return;
        }

        var palette = Palettes[settings.Accent];
        ApplyAccent(resources, ThemeVariant.Light, palette.Light);
        ApplyAccent(resources, ThemeVariant.Dark, palette.Dark);
        Dispatcher.UIThread.Post(() => Changed?.Invoke());
    }

    private static void ApplyAccent(ResourceDictionary resources, ThemeVariant variant,
        AccentColors colors)
    {
        if (!resources.ThemeDictionaries.TryGetValue(variant, out var provider) ||
            provider is not ResourceDictionary dictionary)
        {
            return;
        }

        dictionary["AccentBrush"] = new SolidColorBrush(Color.Parse(colors.Accent));
        dictionary["AccentHoverBrush"] = new SolidColorBrush(Color.Parse(colors.Hover));
        dictionary["AccentPressedBrush"] = new SolidColorBrush(Color.Parse(colors.Pressed));
        dictionary["AccentSoftBrush"] = new SolidColorBrush(Color.Parse(colors.Soft));
        dictionary["AccentTextBrush"] = new SolidColorBrush(Color.Parse(colors.Text));
        dictionary["AccentForegroundBrush"] = new SolidColorBrush(Color.Parse(colors.Foreground));
    }
}
