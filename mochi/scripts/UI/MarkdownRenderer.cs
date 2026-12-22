using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Mochi.UI;

/// <summary>A deliberately small Markdown-to-BBCode renderer for the artifact preview.</summary>
public static partial class MarkdownRenderer
{
    [GeneratedRegex(@"\*\*(.+?)\*\*", RegexOptions.Compiled)]
    private static partial Regex Bold();

    [GeneratedRegex(@"`([^`]+)`", RegexOptions.Compiled)]
    private static partial Regex Code();

    [GeneratedRegex(@"\[([^\]]+)\]\(([^)]+)\)", RegexOptions.Compiled)]
    private static partial Regex Link();

    [GeneratedRegex(@"==(.+?)==", RegexOptions.Compiled)]
    private static partial Regex Highlight();

    [GeneratedRegex(@"^\d+\.\s+", RegexOptions.Compiled)]
    private static partial Regex OrderedPrefix();

    public static string Escape(string text) => text.Replace("[", "[lb]", StringComparison.Ordinal);

    public static string PlainText(string text) => text.Replace("[lb]", "[", StringComparison.Ordinal);

    public static string ToPlainText(string markdown)
    {
        var builder = new StringBuilder();
        foreach (var line in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0)
            {
                builder.Append(' ');
                continue;
            }

            trimmed = trimmed.TrimStart('#', '>', '-', '*', ' ');
            if (trimmed.StartsWith("[ ] ", StringComparison.Ordinal) ||
                trimmed.StartsWith("[x] ", StringComparison.Ordinal))
            {
                trimmed = trimmed[4..];
            }

            trimmed = Bold().Replace(trimmed, "$1");
            trimmed = Code().Replace(trimmed, "$1");
            trimmed = Highlight().Replace(trimmed, "$1");
            builder.Append(trimmed).Append(' ');
        }

        return Regex.Replace(builder.ToString(), @"\s+", " ").Trim();
    }

    public static string ToBbcode(string markdown)
    {
        var output = new StringBuilder();
        var inCodeBlock = false;
        foreach (var rawLine in markdown.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.TrimEnd();
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                inCodeBlock = !inCodeBlock;
                continue;
            }

            if (inCodeBlock)
            {
                output.Append("[font_size=13][color=#C9D1DA]")
                    .Append(Escape(line)).Append("[/color][/font_size]\n");
                continue;
            }

            if (line.Length == 0)
            {
                output.Append('\n');
                continue;
            }

            if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                output.Append("[font_size=26][color=#E4E9EF][b]")
                    .Append(Inline(line[2..])).Append("[/b][/color][/font_size]\n\n");
                continue;
            }

            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                output.Append("[font_size=19][color=#8ECBF3][b]")
                    .Append(Inline(line[3..])).Append("[/b][/color][/font_size]\n\n");
                continue;
            }

            if (line.StartsWith("### ", StringComparison.Ordinal))
            {
                output.Append("[font_size=16][color=#E4E9EF][b]")
                    .Append(Inline(line[4..])).Append("[/b][/color][/font_size]\n");
                continue;
            }

            if (line.StartsWith("> ", StringComparison.Ordinal))
            {
                output.Append("[color=#4E5965]▏ [/color][color=#99A4B0]")
                    .Append(Inline(line[2..])).Append("[/color]\n");
                continue;
            }

            if (line.StartsWith("- [ ] ", StringComparison.Ordinal) ||
                line.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase))
            {
                var isChecked = line[3] == 'x' || line[3] == 'X';
                output.Append("[color=#4F9EDA]").Append(isChecked ? "☑" : "□")
                    .Append("[/color]  ").Append(Inline(line[6..])).Append('\n');
                continue;
            }

            if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                output.Append("[color=#4F9EDA]•[/color]  ").Append(Inline(line[2..])).Append('\n');
                continue;
            }

            if (line is "---" or "***" or "___")
            {
                output.Append("[color=#3C4550]────────────────────────[/color]\n");
                continue;
            }

            output.Append(Inline(line)).Append('\n');
        }

        return output.ToString().TrimEnd();
    }

    private static string Inline(string text)
    {
        var codeTokens = new List<string>();
        text = Code().Replace(text, match =>
        {
            codeTokens.Add(match.Groups[1].Value);
            return $"\u0001{codeTokens.Count - 1}\u0002";
        });

        text = Escape(text);
        text = Bold().Replace(text, "[b]$1[/b]");
        text = Highlight().Replace(text, "[color=#8ECBF3][bgcolor=#253E52] $1 [/bgcolor][/color]");
        text = Link().Replace(text, "[color=#4F9EDA][u]$1[/u][/color]");
        for (var index = 0; index < codeTokens.Count; index++)
        {
            text = text.Replace($"\u0001{index}\u0002",
                $"[color=#8ECBF3][bgcolor=#363D47] {Escape(codeTokens[index])} [/bgcolor][/color]",
                StringComparison.Ordinal);
        }

        return text;
    }

}
