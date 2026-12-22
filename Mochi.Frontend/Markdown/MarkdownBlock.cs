using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.Markdown;

/// <summary>
/// A deliberately small Markdown renderer for Agent messages. It handles the
/// subset the workbench used before the Avalonia migration: headings, quotes,
/// lists, fenced code, bold, inline code, highlights and links.
/// </summary>
public sealed partial class MarkdownBlock : SelectableTextBlock
{
    public static readonly StyledProperty<string> MarkdownProperty =
        AvaloniaProperty.Register<MarkdownBlock, string>(nameof(Markdown), "");

    private IBrush _textBrush = Brush.Parse("#1B1B1B");
    private IBrush _softBrush = Brush.Parse("#424242");
    private IBrush _mutedBrush = Brush.Parse("#616161");
    private IBrush _accentBrush = Brush.Parse("#0067C0");
    private IBrush _accentTextBrush = Brush.Parse("#005A9E");
    private IBrush _codeTextBrush = Brush.Parse("#005A9E");
    private IBrush _codeBackgroundBrush = Brush.Parse("#F3F3F3");
    private IBrush _codeBlockBackgroundBrush = Brush.Parse("#F5F5F5");
    private IBrush _highlightBrush = Brush.Parse("#FFF4CE");
    private IBrush _quoteBrush = Brush.Parse("#8A8A8A");
    private IBrush _ruleBrush = Brush.Parse("#D4D4D4");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    static MarkdownBlock()
    {
        MarkdownProperty.Changed.AddClassHandler<MarkdownBlock>((block, _) => block.Rebuild());
    }

    public MarkdownBlock()
    {
        RefreshBrushes();
        FontSize = 14;
        LineHeight = 22;
        TextWrapping = TextWrapping.Wrap;
        Inlines = [];
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ThemeManager.Changed += OnThemeChanged;
        if (Application.Current is { } application)
        {
            application.ActualThemeVariantChanged += OnApplicationThemeChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ThemeManager.Changed -= OnThemeChanged;
        if (Application.Current is { } application)
        {
            application.ActualThemeVariantChanged -= OnApplicationThemeChanged;
        }

        base.OnDetachedFromVisualTree(e);
    }

    public string Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value ?? "");
    }

    private void Rebuild()
    {
        RefreshBrushes();
        Inlines!.Clear();
        var lines = Markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var inCodeBlock = false;

        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }

            if (inCodeBlock)
            {
                Inlines.Add(new Run(line)
                {
                    FontFamily = MonoFont,
                    FontSize = 13,
                    Foreground = _softBrush,
                    Background = _codeBlockBackgroundBrush
                });
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.Length == 0)
            {
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                AddInline(line[2..], 24, FontWeight.Bold, _textBrush);
                Inlines.Add(new LineBreak());
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                AddInline(line[3..], 19, FontWeight.Bold, _accentTextBrush);
                Inlines.Add(new LineBreak());
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                AddInline(line[4..], 16, FontWeight.Bold, _textBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("> ", StringComparison.Ordinal))
            {
                AddRun("▏ ", 14, FontWeight.Normal, _quoteBrush);
                AddInline(line[2..], 14, FontWeight.Normal, _mutedBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("- [ ] ", StringComparison.Ordinal) ||
                line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase))
            {
                var isChecked = char.ToLowerInvariant(line[4]) == 'x';
                AddRun(isChecked ? "☑  " : "□  ", 14, FontWeight.Normal, _accentBrush);
                AddInline(line[6..], 14, FontWeight.Normal, _textBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                AddRun("•  ", 14, FontWeight.Normal, _accentBrush);
                AddInline(line[2..], 14, FontWeight.Normal, _textBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line is "---" or "***" or "___")
            {
                AddRun("────────────────────────", 14, FontWeight.Normal, _ruleBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            AddInline(line, 14, FontWeight.Normal, _textBrush);
            Inlines.Add(new LineBreak());
        }

        if (Inlines.Count > 0 && Inlines[^1] is LineBreak)
        {
            Inlines.RemoveAt(Inlines.Count - 1);
        }
    }

    private void OnThemeChanged() => Rebuild();

    private void OnApplicationThemeChanged(object? sender, EventArgs e) => Rebuild();

    private void RefreshBrushes()
    {
        _textBrush = ResolveBrush("TextBrush", "#1B1B1B");
        _softBrush = ResolveBrush("TextSoftBrush", "#424242");
        _mutedBrush = ResolveBrush("MutedBrush", "#616161");
        _accentBrush = ResolveBrush("AccentBrush", "#0067C0");
        _accentTextBrush = ResolveBrush("AccentTextBrush", "#005A9E");
        _codeTextBrush = ResolveBrush("CodeTextBrush", "#005A9E");
        _codeBackgroundBrush = ResolveBrush("CodeBackgroundBrush", "#F3F3F3");
        _codeBlockBackgroundBrush = ResolveBrush("CodeBlockBackgroundBrush", "#F5F5F5");
        _highlightBrush = ResolveBrush("HighlightBrush", "#FFF4CE");
        _quoteBrush = ResolveBrush("QuoteBrush", "#8A8A8A");
        _ruleBrush = ResolveBrush("RuleBrush", "#D4D4D4");
        Foreground = _textBrush;
    }

    private static IBrush ResolveBrush(string key, string fallback)
    {
        if (Application.Current is { } application &&
            application.TryFindResource(key, application.ActualThemeVariant, out var value) &&
            value is IBrush brush)
        {
            return brush;
        }

        return Brush.Parse(fallback);
    }

    private void AddInline(string text, double fontSize, FontWeight weight, IBrush foreground)
    {
        var index = 0;
        foreach (Match match in InlinePattern().Matches(text))
        {
            if (match.Index > index)
            {
                AddRun(text[index..match.Index], fontSize, weight, foreground);
            }

            if (match.Groups["code"].Success)
            {
                AddRun(match.Groups["code"].Value, Math.Max(12, fontSize - 1), weight, _codeTextBrush,
                    MonoFont, _codeBackgroundBrush);
            }
            else if (match.Groups["bold"].Success)
            {
                AddRun(match.Groups["bold"].Value, fontSize, FontWeight.Bold, foreground);
            }
            else if (match.Groups["highlight"].Success)
            {
                AddRun(" " + match.Groups["highlight"].Value + " ", fontSize, weight, _accentTextBrush,
                    background: _highlightBrush);
            }
            else if (match.Groups["link"].Success)
            {
                AddRun(match.Groups["link"].Value, fontSize, weight, _accentTextBrush,
                    decorations: Avalonia.Media.TextDecorations.Underline);
            }

            index = match.Index + match.Length;
        }

        if (index < text.Length)
        {
            AddRun(text[index..], fontSize, weight, foreground);
        }
    }

    private void AddRun(string text, double fontSize, FontWeight weight, IBrush foreground,
        FontFamily? fontFamily = null, IBrush? background = null,
        TextDecorationCollection? decorations = null)
    {
        var run = new Run(text)
        {
            FontSize = fontSize,
            FontWeight = weight,
            Foreground = foreground,
            Background = background,
            TextDecorations = decorations
        };
        if (fontFamily is not null)
        {
            run.FontFamily = fontFamily;
        }

        Inlines!.Add(run);
    }

    [GeneratedRegex(
        @"`(?<code>[^`]+)`|\*\*(?<bold>.+?)\*\*|==(?<highlight>.+?)==|\[(?<link>[^\]]+)\]\([^)]+\)",
        RegexOptions.Compiled)]
    private static partial Regex InlinePattern();
}
