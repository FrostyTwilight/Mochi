using System.Text;
using System.Text.RegularExpressions;

namespace Mochi.Frontend.Core;

public sealed record SynthesisResult(
    string Title,
    ArtifactKind Kind,
    string Markdown,
    IReadOnlyList<string> Keywords,
    int ActionCount);

/// <summary>
/// Local, deterministic cross-record analysis. It extracts recurring themes,
/// links co-occurring concepts, turns commitments into a checklist and keeps
/// every statement tied to the source records that produced it.
/// </summary>
public sealed partial class SynthesisEngine
{
    private const int MaxKeywords = 4;

    [GeneratedRegex(@"(?<=[。！？!?；;])", RegexOptions.Compiled)]
    private static partial Regex SentenceBoundary();

    [GeneratedRegex(@"^\s*(?:[-*•·]+|\d+[\.、)])\s*", RegexOptions.Compiled)]
    private static partial Regex LeadingMarker();

    [GeneratedRegex(@"[\u4e00-\u9fff]{2,}", RegexOptions.Compiled)]
    private static partial Regex ChineseRun();

    [GeneratedRegex(@"[A-Za-z][A-Za-z0-9\-]{2,}", RegexOptions.Compiled)]
    private static partial Regex LatinWord();

    [GeneratedRegex(@"(?:需要|应该|记得|待办[:：]?|下一步(?:要|需要|应该|先)?|计划|准备(?:要)?|务必|别忘(?:记)?|(?<!优)先|争取|尽快|安排)", RegexOptions.Compiled)]
    private static partial Regex ActionCue();

    [GeneratedRegex(@"^(?:(?:周|星期)[一二三四五六日天]|今天|明天|后天|本周|下周|本月|月底|今晚|明早)[^，。；;]{0,12}(?:前|内|要|去|约|完成|提交|整理|复盘|联系|发送|确认)", RegexOptions.Compiled)]
    private static partial Regex TemporalCue();

    [GeneratedRegex(@"^(?:应该|需要|要|先|去|尽快|务必|记得|请|争取|下一步)+", RegexOptions.Compiled)]
    private static partial Regex ActionPrefix();

    private const string StrongStopChars = "的了是在和与及或也都而就我你他她它们这那有没不很更把被让给向从到对于之其等个些吗呢吧着啊呀哦";

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "一个", "一些", "一下", "一点", "一直", "一样", "这个", "那个", "这些", "那些", "这里", "那里",
        "我们", "你们", "他们", "她们", "它们", "自己", "什么", "怎么", "为什么", "哪里", "哪些",
        "可以", "需要", "应该", "能够", "可能", "已经", "现在", "今天", "明天", "昨天", "最近",
        "然后", "但是", "不过", "因为", "所以", "如果", "虽然", "而且", "并且", "或者", "还是",
        "只是", "就是", "没有", "不是", "而是", "主要", "非常", "比较", "真的", "确实", "当然",
        "其实", "同时", "其中", "其他", "另外", "关于", "通过", "进行", "以及", "之后", "之前",
        "以后", "以前", "起来", "出来", "下来", "过去", "觉得", "认为", "看到", "听到", "读到",
        "东西", "事情", "时候", "地方", "方面", "部分", "方式", "方法", "样子", "感觉", "希望",
        "想要", "准备", "计划", "开始", "继续", "发现", "出现", "存在", "应该", "不要", "不能",
        "不会", "有点", "有些", "很多", "许多", "所有", "每个", "每天", "之后", "之前", "之间",
        "目前", "当前", "基本", "直接", "一起", "一次", "两种", "三位", "两家", "几个", "三条"
    };

    public SynthesisResult Synthesize(IReadOnlyList<RecordItem> records, ArtifactKind kind,
        string? title = null, DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            throw new ArgumentException("至少需要一条记录才能开始整理。", nameof(records));
        }

        var ordered = records.OrderBy(r => r.CreatedAt).ThenBy(r => r.Id, StringComparer.Ordinal).ToList();
        var sentences = BuildSentences(ordered);
        var keywordStats = BuildKeywordStats(sentences);
        var selected = SelectKeywords(keywordStats, records.Count);
        var pair = FindStrongestPair(selected);
        var actions = ExtractActions(ordered);
        var questions = ExtractQuestions(sentences);
        var resolvedTitle = ResolveTitle(title, selected, kind, now ?? DateTimeOffset.Now);

        var builder = new StringBuilder();
        builder.Append("# ").Append(resolvedTitle).Append("\n\n");
        builder.Append("> ").Append(kind.ToDisplayName())
            .Append(" · ").Append(ordered.Count).Append(" 条记录 · 整理于 ")
            .Append((now ?? DateTimeOffset.Now).ToString("yyyy年M月d日 HH:mm"))
            .Append("\n\n");

        if (kind == ArtifactKind.Checklist)
        {
            AppendSummary(builder, ordered, selected, pair, actions, questions, now);
            AppendActions(builder, actions);
            AppendThemes(builder, "推进线索", selected, sentences, ordered.Count);
            AppendQuestions(builder, questions, "风险与卡点");
            AppendSources(builder, ordered);
        }
        else if (kind == ArtifactKind.Note)
        {
            AppendSummary(builder, ordered, selected, pair, actions, questions, now);
            AppendThemes(builder, "关键概念", selected, sentences, ordered.Count);
            AppendFindings(builder, selected, pair, actions, questions);
            AppendQuestions(builder, questions, "继续追问");
            AppendActions(builder, actions, includeWhenEmpty: false);
            AppendSources(builder, ordered);
        }
        else
        {
            AppendSummary(builder, ordered, selected, pair, actions, questions, now);
            AppendFindings(builder, selected, pair, actions, questions);
            AppendThemes(builder, "主题拆解", selected, sentences, ordered.Count);
            AppendActions(builder, actions);
            AppendQuestions(builder, questions, "待验证与风险");
            AppendSources(builder, ordered);
        }

        return new SynthesisResult(
            resolvedTitle,
            kind,
            builder.ToString().TrimEnd() + "\n",
            selected.Select(s => s.Word).ToList(),
            actions.Count);
    }

    private static List<SentenceUnit> BuildSentences(IReadOnlyList<RecordItem> records)
    {
        var result = new List<SentenceUnit>();
        for (var refIndex = 0; refIndex < records.Count; refIndex++)
        {
            foreach (var sentence in SplitSentences(records[refIndex].Content))
            {
                result.Add(new SentenceUnit(sentence, refIndex + 1, result.Count, ExtractCandidates(sentence)));
            }
        }

        return result;
    }

    private static IEnumerable<string> SplitSentences(string text)
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            foreach (var part in SentenceBoundary().Split(line))
            {
                var sentence = CleanSentence(part);
                if (sentence.Length > 1)
                {
                    yield return sentence;
                }
            }
        }
    }

    private static string CleanSentence(string value) =>
        LeadingMarker().Replace(value, "").Trim();

    private static List<string> ExtractCandidates(string text)
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match runMatch in ChineseRun().Matches(text))
        {
            var run = runMatch.Value;
            for (var length = 2; length <= Math.Min(4, run.Length); length++)
            {
                for (var start = 0; start + length <= run.Length; start++)
                {
                    var token = run.Substring(start, length);
                    if (IsCandidate(token))
                    {
                        tokens.Add(token);
                    }
                }
            }
        }

        foreach (Match wordMatch in LatinWord().Matches(text))
        {
            var word = wordMatch.Value.ToLowerInvariant();
            if (!StopWords.Contains(word))
            {
                tokens.Add(word);
            }
        }

        return tokens.ToList();
    }

    private static bool IsCandidate(string token)
    {
        if (token.Length is < 2 or > 4 || StopWords.Contains(token))
        {
            return false;
        }

        if (token.Any(c => StrongStopChars.Contains(c)))
        {
            return false;
        }

        return token.Any(c => c != token[0]);
    }

    private static List<KeywordStat> BuildKeywordStats(IReadOnlyList<SentenceUnit> sentences)
    {
        var stats = new Dictionary<string, KeywordStat>(StringComparer.Ordinal);
        foreach (var sentence in sentences)
        {
            foreach (var token in sentence.Tokens)
            {
                if (!stats.TryGetValue(token, out var stat))
                {
                    stat = new KeywordStat(token);
                    stats[token] = stat;
                }

                stat.SentenceIds.Add(sentence.Order);
                stat.Refs.Add(sentence.Ref);
            }
        }

        return stats.Values
            .OrderByDescending(s => s.Score)
            .ThenBy(s => s.Word, StringComparer.Ordinal)
            .ToList();
    }

    private static List<KeywordStat> SelectKeywords(IReadOnlyList<KeywordStat> ranked, int recordCount)
    {
        var selected = new List<KeywordStat>();
        foreach (var candidate in ranked)
        {
            if (selected.Count == MaxKeywords)
            {
                break;
            }

            if (selected.Any(s =>
                    s.Word.Contains(candidate.Word, StringComparison.Ordinal) ||
                    candidate.Word.Contains(s.Word, StringComparison.Ordinal)))
            {
                continue;
            }

            if (recordCount > 1 && selected.Any(s => Jaccard(s.Refs, candidate.Refs) >= 0.8))
            {
                continue;
            }

            selected.Add(candidate);
        }

        if (selected.Count == 0)
        {
            selected.AddRange(ranked.Take(Math.Min(3, ranked.Count)));
        }

        return selected;
    }

    private static double Jaccard(HashSet<int> left, HashSet<int> right)
    {
        var union = left.Count + right.Count - left.Count(right.Contains);
        return union == 0 ? 0 : left.Count(right.Contains) / (double)union;
    }

    private static (KeywordStat Left, KeywordStat Right, int Count)? FindStrongestPair(
        IReadOnlyList<KeywordStat> selected)
    {
        (KeywordStat Left, KeywordStat Right, int Count)? best = null;
        for (var i = 0; i < selected.Count; i++)
        {
            for (var j = i + 1; j < selected.Count; j++)
            {
                var count = selected[i].Refs.Count(selected[j].Refs.Contains);
                // A single overlapping record is a coincidence, not a stable link.
                if (count >= 2 && (best is null || count > best.Value.Count))
                {
                    best = (selected[i], selected[j], count);
                }
            }
        }

        return best;
    }

    private static List<ActionItem> ExtractActions(IReadOnlyList<RecordItem> records)
    {
        var actions = new List<ActionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < records.Count; index++)
        {
            foreach (var sentence in SplitSentences(records[index].Content))
            {
                var clauses = Regex.Split(sentence.TrimEnd('。', '！', '.', '!', '？', '?', '；', ';'), "[，,；;]")
                    .Select(c => c.Trim())
                    .Where(c => c.Length > 0)
                    .ToList();
                for (var clauseIndex = 0; clauseIndex < clauses.Count; clauseIndex++)
                {
                    var clause = clauses[clauseIndex];
                    var cue = ActionCue().Match(clause);
                    string actionText;
                    if (cue.Success && cue.Index <= 8)
                    {
                        actionText = clause[(cue.Index + cue.Length)..];
                    }
                    else if (TemporalCue().IsMatch(clause))
                    {
                        actionText = clause;
                    }
                    else
                    {
                        continue;
                    }

                    while (clauseIndex + 1 < clauses.Count &&
                           Regex.IsMatch(clauses[clauseIndex + 1], "^(?:并|并且|然后|再|同时|另外|最后|接着)"))
                    {
                        actionText += "，" + clauses[++clauseIndex];
                    }

                    actionText = ActionPrefix().Replace(actionText, "").Trim(' ', '，', '、', '：', ':');
                    if (actionText.Length < 3)
                    {
                        continue;
                    }

                    if (actionText.Length > 72)
                    {
                        actionText = actionText[..71] + "…";
                    }

                    if (seen.Add(actionText))
                    {
                        actions.Add(new ActionItem(actionText, index + 1));
                    }
                }
            }
        }

        return actions;
    }

    private static List<QuestionItem> ExtractQuestions(IReadOnlyList<SentenceUnit> sentences)
    {
        var result = new List<QuestionItem>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sentence in sentences)
        {
            if (!(sentence.Text.EndsWith('？') || sentence.Text.EndsWith('?') ||
                  Regex.IsMatch(sentence.Text, "是否|能否|要不要|会不会|如何|怎么|为什么|担心|不确定|风险")))
            {
                continue;
            }

            var text = sentence.Text.Length > 90 ? sentence.Text[..89] + "…" : sentence.Text;
            if (seen.Add(text))
            {
                result.Add(new QuestionItem(text, sentence.Ref));
            }
        }

        return result;
    }

    private static string ResolveTitle(string? explicitTitle, IReadOnlyList<KeywordStat> keywords,
        ArtifactKind kind, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(explicitTitle))
        {
            return explicitTitle.Trim();
        }

        var baseTitle = keywords.Count switch
        {
            >= 2 => $"{keywords[0].Word} × {keywords[1].Word}",
            1 => keywords[0].Word,
            _ => $"记录整理 · {now:MM月dd日 HH:mm}"
        };
        return $"{baseTitle} · {kind.ToDisplayName()}";
    }

    private static void AppendSummary(StringBuilder builder, IReadOnlyList<RecordItem> records,
        IReadOnlyList<KeywordStat> keywords, (KeywordStat Left, KeywordStat Right, int Count)? pair,
        IReadOnlyList<ActionItem> actions, IReadOnlyList<QuestionItem> questions, DateTimeOffset? now)
    {
        builder.Append("## 摘要\n\n");
        var first = records[0].CreatedAt;
        var last = records[^1].CreatedAt;
        var dayCount = records.Select(r => DateOnly.FromDateTime(r.CreatedAt.DateTime)).Distinct().Count();
        var span = dayCount == 1
            ? $"集中在 **{first:yyyy年M月d日}**"
            : $"跨越 **{dayCount}** 天（{first:yyyy年M月d日}—{last:M月d日}）";
        builder.Append("这批 **").Append(records.Count).Append("** 条记录").Append(span).Append("。");

        if (keywords.Count > 0)
        {
            builder.Append("主要内容围绕").Append(KeywordList(keywords.Take(3).Select(k => k.Word))).Append("展开。");
        }
        else
        {
            builder.Append("记录较短，暂未形成稳定的关键词线索，建议先补充更完整的背景与目标。");
        }

        if (pair is not null)
        {
            builder.Append("其中「").Append(pair.Value.Left.Word).Append("」与「")
                .Append(pair.Value.Right.Word).Append("」在 **").Append(pair.Value.Count)
                .Append("** 条记录中同时出现，是当前最紧密的一组关联。");
        }
        else if (keywords.Count >= 2)
        {
            builder.Append("几个主题之间尚未形成明显的共现关系，可以分头补充证据。");
        }

        if (actions.Count > 0)
        {
            builder.Append("已识别 **").Append(actions.Count).Append("** 个行动项");
            builder.Append(questions.Count > 0 ? "与 **" + questions.Count + "** 处待验证信号。" : "。");
        }
        else
        {
            builder.Append(questions.Count > 0
                ? "另有 **" + questions.Count + "** 处待验证信号。"
                : "暂未识别到明确的行动项或疑问。");
        }

        builder.Append("\n\n");
    }

    private static void AppendFindings(StringBuilder builder, IReadOnlyList<KeywordStat> keywords,
        (KeywordStat Left, KeywordStat Right, int Count)? pair, IReadOnlyList<ActionItem> actions,
        IReadOnlyList<QuestionItem> questions)
    {
        builder.Append("## 核心发现\n\n");
        if (keywords.Count > 0)
        {
            var distribution = string.Join("；", keywords.Take(3).Select(k =>
                $"「{k.Word}」出现在 {k.Refs.Count} 条记录中"));
            builder.Append("- **焦点分布**：").Append(distribution).Append("。\n");
        }
        else
        {
            builder.Append("- **焦点分布**：记录内容较短，还不足以归纳稳定主题。\n");
        }

        if (pair is not null)
        {
            builder.Append("- **概念关联**：「").Append(pair.Value.Left.Word).Append("」与「")
                .Append(pair.Value.Right.Word).Append("」共同出现于 **").Append(pair.Value.Count)
                .Append("** 条记录中，说明这两条线索值得放在一起判断。\n");
        }
        else
        {
            builder.Append("- **概念关联**：尚未发现两个主题在两条以上记录中共同出现，当前线索较为分散。\n");
        }

        if (actions.Count > 0)
        {
            var first = actions[0];
            builder.Append("- **行动线索**：已识别 **").Append(actions.Count)
                .Append("** 个行动项，包括“").Append(Inline(first.Text)).Append("” [").Append(first.Ref).Append("]。\n");
        }
        else
        {
            builder.Append("- **行动线索**：记录中没有明确的行动指令，下一步适合先补全背景或目标。\n");
        }

        builder.Append(questions.Count > 0
            ? "- **待验证**：有 **" + questions.Count + "** 处疑问或风险信号，已汇总在下方，建议在下一次整理前逐条回答。\n"
            : "- **待验证**：当前以陈述为主，还没有被明确写下的疑问或风险。\n");
        builder.Append('\n');
    }

    private static void AppendThemes(StringBuilder builder, string heading,
        IReadOnlyList<KeywordStat> keywords, IReadOnlyList<SentenceUnit> sentences, int recordCount)
    {
        builder.Append("## ").Append(heading).Append("\n\n");
        if (keywords.Count == 0)
        {
            builder.Append("暂未提取到可命名的主题。补充记录中的具体对象、目标或困难后再试。\n\n");
            return;
        }

        var selectedWords = keywords.Select(k => k.Word).ToHashSet(StringComparer.Ordinal);
        for (var index = 0; index < keywords.Count; index++)
        {
            var keyword = keywords[index];
            builder.Append("### ").Append((index + 1).ToString("00")).Append(" · ")
                .Append(Inline(keyword.Word)).Append("\n\n");
            builder.Append("在 **").Append(keyword.Refs.Count).Append("** 条记录中出现");

            var related = keywords
                .Where(k => k != keyword)
                .Select(k => (Keyword: k, Count: keyword.Refs.Count(k.Refs.Contains)))
                .Where(x => x.Count > 0)
                .OrderByDescending(x => x.Count)
                .Take(2)
                .ToList();
            if (related.Count > 0)
            {
                builder.Append("，并与").Append(KeywordList(related.Select(x => x.Keyword.Word)))
                    .Append("共同出现");
            }

            builder.Append("。\n\n");
            var evidence = sentences
                .Where(s => s.Tokens.Contains(keyword.Word))
                .OrderByDescending(s => s.Tokens.Count(t => selectedWords.Contains(t)))
                .ThenBy(s => s.Order)
                .Take(2)
                .ToList();
            foreach (var sentence in evidence)
            {
                var excerpt = sentence.Text.Length > 110 ? sentence.Text[..109] + "…" : sentence.Text;
                builder.Append("> ").Append(Inline(excerpt)).Append(" [").Append(sentence.Ref).Append("]\n");
            }

            builder.Append('\n');
        }
    }

    private static void AppendActions(StringBuilder builder, IReadOnlyList<ActionItem> actions,
        bool includeWhenEmpty = true)
    {
        if (actions.Count == 0 && !includeWhenEmpty)
        {
            return;
        }

        builder.Append("## 行动清单\n\n");
        if (actions.Count == 0)
        {
            builder.Append("记录中没有识别到明确的行动指令。可以从最关注的线索开始，补写一条“下一步要做什么”。\n\n");
            return;
        }

        foreach (var action in actions)
        {
            builder.Append("- [ ] ").Append(Inline(action.Text)).Append(" · 来源 ").Append(action.Ref).Append('\n');
        }

        builder.Append('\n');
    }

    private static void AppendQuestions(StringBuilder builder, IReadOnlyList<QuestionItem> questions,
        string heading)
    {
        builder.Append("## ").Append(heading).Append("\n\n");
        if (questions.Count == 0)
        {
            builder.Append("暂时没有需要额外验证的疑问或风险。\n\n");
            return;
        }

        foreach (var question in questions)
        {
            builder.Append("- ").Append(Inline(question.Text)).Append(" [").Append(question.Ref).Append("]\n");
        }

        builder.Append('\n');
    }

    private static void AppendSources(StringBuilder builder, IReadOnlyList<RecordItem> records)
    {
        builder.Append("## 来源\n\n");
        for (var index = 0; index < records.Count; index++)
        {
            var record = records[index];
            var excerpt = record.Content.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (excerpt.Length > 76)
            {
                excerpt = excerpt[..75] + "…";
            }

            builder.Append(index + 1).Append(". ").Append(record.CreatedAt.ToString("MM-dd HH:mm"))
                .Append(" · ").Append(Inline(record.Category)).Append(" · ").Append(Inline(excerpt)).Append('\n');
        }

        builder.Append('\n');
    }

    private static string KeywordList(IEnumerable<string> words) =>
        string.Join("、", words.Select(w => $"「{Inline(w)}」"));

    private static string Inline(string value)
    {
        var singleLine = value.Replace("\r", " ").Replace("\n", " ").Trim();
        return singleLine
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("*", "\\*", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("`", "\\`", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal)
            .Replace("]", "\\]", StringComparison.Ordinal)
            .Replace("#", "\\#", StringComparison.Ordinal)
            .Replace(">", "\\>", StringComparison.Ordinal);
    }

    private sealed class KeywordStat(string word)
    {
        public string Word { get; } = word;
        public HashSet<int> SentenceIds { get; } = [];
        public HashSet<int> Refs { get; } = [];
        public double Score => SentenceIds.Count * 4 + Refs.Count * 2 + Word.Length * 0.4;
    }

    private sealed record SentenceUnit(string Text, int Ref, int Order, List<string> Tokens);
    private sealed record ActionItem(string Text, int Ref);
    private sealed record QuestionItem(string Text, int Ref);
}
