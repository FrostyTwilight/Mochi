using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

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

    private static readonly IBrush TextBrush = Brush.Parse("#4D3826");
    private static readonly IBrush SoftBrush = Brush.Parse("#6D5339");
    private static readonly IBrush MutedBrush = Brush.Parse("#977655");
    private static readonly IBrush AccentBrush = Brush.Parse("#A85E00");
    private static readonly IBrush AccentTextBrush = Brush.Parse("#7A4E00");
    private static readonly IBrush CodeTextBrush = Brush.Parse("#9C4708");
    private static readonly IBrush CodeBackgroundBrush = Brush.Parse("#FFF0C2");
    private static readonly IBrush CodeBlockBackgroundBrush = Brush.Parse("#FFF1CC");
    private static readonly IBrush HighlightBrush = Brush.Parse("#FFE08A");
    private static readonly IBrush QuoteBrush = Brush.Parse("#BD8D3B");
    private static readonly IBrush RuleBrush = Brush.Parse("#E3CA8B");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    static MarkdownBlock()
    {
        MarkdownProperty.Changed.AddClassHandler<MarkdownBlock>((block, _) => block.Rebuild());
    }

    public MarkdownBlock()
    {
        Foreground = TextBrush;
        FontSize = 14;
        LineHeight = 22;
        TextWrapping = TextWrapping.Wrap;
        Inlines = [];
    }

    public string Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value ?? "");
    }

    private void Rebuild()
    {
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
                    Foreground = SoftBrush,
                    Background = CodeBlockBackgroundBrush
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
                AddInline(line[2..], 24, FontWeight.Bold, TextBrush);
                Inlines.Add(new LineBreak());
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                AddInline(line[3..], 19, FontWeight.Bold, AccentTextBrush);
                Inlines.Add(new LineBreak());
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                AddInline(line[4..], 16, FontWeight.Bold, TextBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("> ", StringComparison.Ordinal))
            {
                AddRun("▏ ", 14, FontWeight.Normal, QuoteBrush);
                AddInline(line[2..], 14, FontWeight.Normal, MutedBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("- [ ] ", StringComparison.Ordinal) ||
                line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase))
            {
                var isChecked = char.ToLowerInvariant(line[4]) == 'x';
                AddRun(isChecked ? "☑  " : "□  ", 14, FontWeight.Normal, AccentBrush);
                AddInline(line[6..], 14, FontWeight.Normal, TextBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                AddRun("•  ", 14, FontWeight.Normal, AccentBrush);
                AddInline(line[2..], 14, FontWeight.Normal, TextBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            if (line is "---" or "***" or "___")
            {
                AddRun("────────────────────────", 14, FontWeight.Normal, RuleBrush);
                Inlines.Add(new LineBreak());
                continue;
            }

            AddInline(line, 14, FontWeight.Normal, TextBrush);
            Inlines.Add(new LineBreak());
        }

        if (Inlines.Count > 0 && Inlines[^1] is LineBreak)
        {
            Inlines.RemoveAt(Inlines.Count - 1);
        }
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
                AddRun(match.Groups["code"].Value, Math.Max(12, fontSize - 1), weight, CodeTextBrush,
                    MonoFont, CodeBackgroundBrush);
            }
            else if (match.Groups["bold"].Success)
            {
                AddRun(match.Groups["bold"].Value, fontSize, FontWeight.Bold, foreground);
            }
            else if (match.Groups["highlight"].Success)
            {
                AddRun(" " + match.Groups["highlight"].Value + " ", fontSize, weight, AccentTextBrush,
                    background: HighlightBrush);
            }
            else if (match.Groups["link"].Success)
            {
                AddRun(match.Groups["link"].Value, fontSize, weight, AccentBrush,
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
