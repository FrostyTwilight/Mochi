using System.Text.RegularExpressions;

namespace Mochi.Frontend.Core;

public sealed record LocalReply(string Content, IReadOnlyList<string> RecordIds);

/// <summary>
/// A local chat reply built from the user's own records. It stays honest about
/// its sources and never pretends that a record said something it did not.
/// </summary>
public static partial class LocalReplyGenerator
{
    private static readonly HashSet<string> QueryStopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "什么", "怎么", "怎样", "如何", "哪些", "哪个", "哪里", "为什么", "是否", "能否", "可以",
        "应该", "需要", "帮我", "给我", "一下", "一些", "这个", "那个", "这些", "那些", "我们",
        "你们", "他们", "今天", "明天", "昨天", "现在", "已经", "接下来", "下来", "起来", "出来",
        "总结", "整理", "归纳", "复盘", "汇总", "整合", "梳理", "提炼", "分析", "看看", "有关",
        "关于", "问题", "内容", "记录", "清单", "待办", "笔记", "计划", "行动", "应该做", "做什么"
    };

    private const string QueryStopChars = "的了是在和与及或也都而就我你他她它们这那有没不很更把被让给向从到对于之其等个些吗呢吧着啊呀哦";

    [GeneratedRegex(@"[\u4e00-\u9fff]{2,}", RegexOptions.Compiled)]
    private static partial Regex ChineseRun();

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9\-]{2,}", RegexOptions.Compiled)]
    private static partial Regex LatinWord();

    public static LocalReply Create(string prompt, IReadOnlyList<RecordItem> allRecords, DateTimeOffset now)
    {
        prompt = prompt.Trim();
        var wantsChecklist = Regex.IsMatch(prompt, "清单|待办|行动|计划|要做|下一步");
        var wantsNote = Regex.IsMatch(prompt, "笔记|概念|知识点|学习");
        var wantsSynthesis = Regex.IsMatch(prompt, "总结|整理|归纳|复盘|汇总|整合|梳理|提炼|分析");

        var terms = ExtractQueryTerms(prompt);
        var matched = allRecords
            .Where(r => terms.Any(t =>
                r.Content.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                r.Category.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(r => terms.Count(t => r.Content.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ThenByDescending(r => r.CreatedAt)
            .ToList();
        var pool = matched.Count > 0
            ? matched
            : allRecords.OrderByDescending(r => r.CreatedAt).ToList();

        if (pool.Count == 0)
        {
            return new LocalReply(
                "本地还没有可关联的记录。你可以先记下背景、现状和最想解决的问题，我会再帮你整理。\n\n" +
                "也可以直接告诉我目标：主题复盘、行动清单，还是结构化笔记。", []);
        }

        var wantedCount = wantsSynthesis ? 10 : 5;
        var chosen = pool.Take(wantedCount).ToList();
        var kind = wantsChecklist ? ArtifactKind.Checklist
            : wantsNote ? ArtifactKind.Note
            : ArtifactKind.Review;
        var result = new SynthesisEngine().Synthesize(chosen, kind, now: now);
        var markdown = Condense(result.Markdown, wantsSynthesis ? 1600 : 1000);
        var intro = wantsSynthesis
            ? $"我从本地记录中找到 **{chosen.Count}** 条相关线索，整理如下。"
            : $"我先结合本地记录中 **{chosen.Count}** 条可能相关的线索，给你一个可继续展开的整理。";

        return new LocalReply(
            $"{intro}\n\n{markdown}\n\n> 这是基于本地记录的结构化整理。继续补充信息后，可以把它生成一份可编辑的产物。",
            chosen.Select(r => r.Id).ToList());
    }

    public static List<string> ExtractQueryTerms(string prompt)
    {
        var stats = new Dictionary<string, (int Count, int Length)>(StringComparer.Ordinal);
        foreach (Match runMatch in ChineseRun().Matches(prompt))
        {
            var run = runMatch.Value;
            for (var length = 2; length <= Math.Min(4, run.Length); length++)
            {
                for (var start = 0; start + length <= run.Length; start++)
                {
                    var token = run.Substring(start, length);
                    if (QueryStopWords.Contains(token) || token.Any(c => QueryStopChars.Contains(c)))
                    {
                        continue;
                    }

                    var existing = stats.TryGetValue(token, out var value) ? value : default;
                    stats[token] = (existing.Count + 1, length);
                }
            }
        }

        foreach (Match wordMatch in LatinWord().Matches(prompt))
        {
            var token = wordMatch.Value.ToLowerInvariant();
            if (QueryStopWords.Contains(token))
            {
                continue;
            }

            var existing = stats.TryGetValue(token, out var value) ? value : default;
            stats[token] = (existing.Count + 1, token.Length);
        }

        var selected = new List<string>();
        foreach (var candidate in stats
                     .OrderByDescending(pair => pair.Value.Count * 3 + pair.Value.Length)
                     .ThenByDescending(pair => pair.Value.Length))
        {
            if (selected.Any(existing =>
                    existing.Contains(candidate.Key, StringComparison.Ordinal) ||
                    candidate.Key.Contains(existing, StringComparison.Ordinal)))
            {
                continue;
            }

            selected.Add(candidate.Key);
            if (selected.Count == 6)
            {
                break;
            }
        }

        return selected;
    }

    private static string Condense(string markdown, int maxLength)
    {
        var sourceIndex = markdown.IndexOf("\n## 来源", StringComparison.Ordinal);
        if (sourceIndex > 0)
        {
            markdown = markdown[..sourceIndex];
        }

        var firstLineEnd = markdown.IndexOf('\n');
        if (firstLineEnd >= 0)
        {
            markdown = markdown[(firstLineEnd + 1)..].TrimStart();
        }

        var blockquoteEnd = markdown.IndexOf("\n\n", StringComparison.Ordinal);
        if (markdown.StartsWith("> ", StringComparison.Ordinal) && blockquoteEnd > 0)
        {
            markdown = markdown[(blockquoteEnd + 2)..].TrimStart();
        }

        if (markdown.Length > maxLength)
        {
            markdown = markdown[..maxLength];
            var lastBreak = markdown.LastIndexOf('\n');
            if (lastBreak > maxLength / 2)
            {
                markdown = markdown[..lastBreak];
            }

            markdown += "\n\n…";
        }

        return markdown.Trim();
    }
}
