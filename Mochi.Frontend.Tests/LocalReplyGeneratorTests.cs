using Mochi.Frontend.Core;

namespace Mochi.Frontend.Tests;

public sealed class LocalReplyGeneratorTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 12, 22, 21, 30, 0, TimeSpan.FromHours(8));

    [Fact]
    public void Create_UsesRelatedRecordsAndIsHonestAboutLocalSources()
    {
        var records = new List<RecordItem>
        {
            new() { Content = "门店周末经常断货，工作日又积压。", Category = "灵感", CreatedAt = Now },
            new() { Content = "周五前约第二位店主复盘补货记录。", Category = "工作", CreatedAt = Now },
            new() { Content = "周末去公园散步。", Category = "生活", CreatedAt = Now }
        };

        var reply = LocalReplyGenerator.Create("库存和补货该怎么复盘？", records, Now);

        Assert.NotEmpty(reply.RecordIds);
        Assert.Contains(reply.RecordIds, id => id == records[0].Id);
        Assert.Contains("本地记录", reply.Content);
        Assert.Contains("断货", reply.Content);
    }

    [Fact]
    public void Create_HandlesAnEmptyWorkbenchWithoutInventingSources()
    {
        var reply = LocalReplyGenerator.Create("帮我整理一下", [], Now);

        Assert.Empty(reply.RecordIds);
        Assert.Contains("本地还没有可关联的记录", reply.Content);
    }
}
