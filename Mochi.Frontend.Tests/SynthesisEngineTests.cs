using Mochi.Frontend.Core;

namespace Mochi.Frontend.Tests;

public sealed class SynthesisEngineTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 22, 21, 30, 0, TimeSpan.FromHours(8));

    private static List<RecordItem> CoffeeRecords()
    {
        return
        [
            Record("用户访谈：独立咖啡店主最在意的不是价格，而是能否稳定供货。", "工作", 0),
            Record("门店现在靠感觉补货：周末经常断货，工作日又积压。", "灵感", 1),
            Record("灵感：做一个面向独立咖啡店的库存预测小工具，先用表格验证需求。", "灵感", 2),
            Record("记得整理 3 份访谈纪要，并把「补货流程」画成一张图。", "工作", 3),
            Record("竞品看了两家：都卖 POS，但库存预测只是附属功能，解释性不够。", "工作", 4),
            Record("周五前约第二位店主复盘上周的补货记录。", "工作", 5)
        ];
    }

    private static RecordItem Record(string content, string category, int minutes) =>
        new()
        {
            Content = content,
            Category = category,
            CreatedAt = Now.AddMinutes(minutes - 60),
            UpdatedAt = Now.AddMinutes(minutes - 60)
        };

    [Fact]
    public void Synthesize_ProducesStructuredReviewWithSourcesAndActions()
    {
        var result = new SynthesisEngine().Synthesize(CoffeeRecords(), ArtifactKind.Review,
            "咖啡店库存工具 · 主题复盘", Now);

        Assert.Equal("# 咖啡店库存工具 · 主题复盘", result.Markdown.Split('\n')[0]);
        Assert.Contains("## 摘要", result.Markdown);
        Assert.Contains("## 核心发现", result.Markdown);
        Assert.Contains("## 主题拆解", result.Markdown);
        Assert.Contains("## 行动清单", result.Markdown);
        Assert.Contains("- [ ] 整理 3 份访谈纪要，并把「补货流程」画成一张图", result.Markdown);
        Assert.Contains("- [ ] 周五前约第二位店主复盘上周的补货记录", result.Markdown);
        Assert.Contains("## 来源", result.Markdown);
        Assert.Contains("6. ", result.Markdown);
        Assert.Contains(result.Keywords, k => k.Contains("库存") || k.Contains("补货"));
        Assert.True(result.ActionCount >= 2);
    }

    [Fact]
    public void Synthesize_ChecklistPutsActionsBeforeThemeBreakdown()
    {
        var result = new SynthesisEngine().Synthesize(CoffeeRecords(), ArtifactKind.Checklist, now: Now);

        var actionIndex = result.Markdown.IndexOf("## 行动清单", StringComparison.Ordinal);
        var themeIndex = result.Markdown.IndexOf("## 推进线索", StringComparison.Ordinal);
        Assert.True(actionIndex > 0);
        Assert.True(themeIndex > actionIndex);
        Assert.Contains("来源 6", result.Markdown);
    }

    [Fact]
    public void Synthesize_DoesNotInventActionsWhenRecordsAreDescriptive()
    {
        var records = new List<RecordItem>
        {
            Record("这家咖啡店的招牌是桂花拿铁。", "生活", 0),
            Record("店里的木质柜台用了很多年。", "生活", 1)
        };

        var result = new SynthesisEngine().Synthesize(records, ArtifactKind.Review, now: Now);

        Assert.Equal(0, result.ActionCount);
        Assert.DoesNotContain("- [ ]", result.Markdown);
        Assert.Contains("没有识别到明确的行动指令", result.Markdown);
    }

    [Fact]
    public void Synthesize_HandlesSingleShortRecordWithoutKeywords()
    {
        var record = Record("嗯。", "未分类", 0);

        var result = new SynthesisEngine().Synthesize([record], ArtifactKind.Note, now: Now);

        Assert.NotEmpty(result.Markdown);
        Assert.Contains("## 摘要", result.Markdown);
        Assert.Contains("## 来源", result.Markdown);
        Assert.Empty(result.Keywords);
    }

    [Fact]
    public void Synthesize_RequiresAtLeastOneRecord()
    {
        Assert.Throws<ArgumentException>(() =>
            new SynthesisEngine().Synthesize([], ArtifactKind.Review, now: Now));
    }

    [Fact]
    public void Synthesize_EscapesMarkdownInRecordText()
    {
        var records = new List<RecordItem>
        {
            Record("需要验证 **价格** 与 [续费](https://example.test) 的关系", "工作", 0),
            Record("价格是否会影响续费？", "工作", 1)
        };

        var result = new SynthesisEngine().Synthesize(records, ArtifactKind.Review, now: Now);

        Assert.Contains("\\*\\*价格\\*\\*", result.Markdown);
        Assert.DoesNotContain("[续费](https://example.test)", result.Markdown);
    }
}
