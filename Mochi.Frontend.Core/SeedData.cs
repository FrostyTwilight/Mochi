namespace Mochi.Frontend.Core;

/// <summary>First-run records so a fresh workbench demonstrates every view.</summary>
public static class SeedData
{
    public static void Populate(WorkbenchData data, DateTimeOffset now)
    {
        data.Categories = ["灵感", "工作", "学习", "生活", "未分类"];
        var today = now.Date;
        var at = (int hour, int minute) => new DateTimeOffset(today.Year, today.Month, today.Day, hour, minute, 0, now.Offset);

        var records = new[]
        {
            NewRecord("用户访谈：独立咖啡店主最在意的不是价格，而是能否稳定供货。", "工作", "速记", at(9, 12)),
            NewRecord("门店现在靠感觉补货：周末经常断货，工作日又积压。", "灵感", "速记", at(10, 5)),
            NewRecord("灵感：做一个面向独立咖啡店的库存预测小工具，先用表格验证需求。", "灵感", "速记", at(11, 20)),
            NewRecord("记得整理 3 份访谈纪要，并把「补货流程」画成一张图。", "工作", "速记", at(13, 40)),
            NewRecord("竞品看了两家：都卖 POS，但库存预测只是附属功能，解释性不够。", "工作", "导入", at(15, 15)),
            NewRecord("周五前约第二位店主复盘上周的补货记录。", "工作", "速记", at(16, 30)),
            NewRecord("读到一句话：好的工具不是替用户做决定，而是让他更早看见问题。", "学习", "速记", at(18, 8))
        };
        data.Records.AddRange(records);

        var engine = new SynthesisEngine();
        var review = engine.Synthesize(records.Take(6).ToList(), ArtifactKind.Review,
            "独立咖啡店库存工具 · 主题复盘", now);
        var checklist = engine.Synthesize(records.Take(6).ToList(), ArtifactKind.Checklist,
            "从访谈到验证 · 本周行动清单", now);

        data.Artifacts.Add(new Artifact
        {
            Title = review.Title,
            Kind = review.Kind,
            Content = review.Markdown,
            SourceRecordIds = records.Take(6).Select(r => r.Id).ToList(),
            CreatedAt = now.AddMinutes(-48),
            UpdatedAt = now.AddMinutes(-48)
        });
        data.Artifacts.Add(new Artifact
        {
            Title = checklist.Title,
            Kind = checklist.Kind,
            Content = checklist.Markdown,
            SourceRecordIds = records.Take(6).Select(r => r.Id).ToList(),
            CreatedAt = now.AddMinutes(-18),
            UpdatedAt = now.AddMinutes(-18)
        });

        var conversation = new Conversation
        {
            Title = "库存工具的第一步怎么走？",
            IsPinned = true,
            CreatedAt = now.AddHours(-2),
            UpdatedAt = now.AddMinutes(-35)
        };
        conversation.Messages.Add(new ChatMessage
        {
            Role = "user",
            Content = "我今天记了几条关于咖啡店库存工具的想法。下一步应该先做什么？",
            Origin = "local",
            CreatedAt = now.AddHours(-2)
        });
        conversation.Messages.Add(new ChatMessage
        {
            Role = "assistant",
            Content = """
                先验证问题，再决定要不要做产品。你的记录里已经出现了一个很具体的矛盾：**周末断货，工作日又积压**。

                ### 可以按这个顺序推进

                1. **补全证据**：整理 3 份访谈纪要，把店主的补货流程画成一张图。
                2. **做低成本验证**：用一张表格回填一位店主上周的补货记录，看能否提前发现断货风险。
                3. **确认付费意愿**：下次访谈时问清楚，现在为解决这个问题每月愿意付出多少时间或成本。

                > 先别急着做 POS。把“预测是否准确、店主要不要用”这两个问题验证清楚，再谈功能范围。

                这组想法还可以在「工作台」勾选相关记录，整理成一份可继续编辑的复盘报告。
                """,
            Origin = "local",
            CreatedAt = now.AddMinutes(-115)
        });
        data.Conversations.Add(conversation);
    }

    private static RecordItem NewRecord(string content, string category, string source, DateTimeOffset createdAt) =>
        new()
        {
            Content = content,
            Category = category,
            Source = source,
            CreatedAt = createdAt,
            UpdatedAt = createdAt
        };
}
