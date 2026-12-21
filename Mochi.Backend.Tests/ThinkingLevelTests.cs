using DeepSeek.Chat;
using Mochi.Backend.Services;

namespace Mochi.Backend.Tests;

public sealed class ThinkingLevelTests
{
    [Fact]
    public void DefaultsToLowAndParsesSupportedLevels()
    {
        Assert.Equal(ChatReasoningEffort.Low, ThinkingLevel.Parse(null));
        Assert.Equal(ChatReasoningEffort.Low, ThinkingLevel.Parse("low"));
        Assert.Equal(ChatReasoningEffort.High, ThinkingLevel.Parse("high"));
        Assert.Equal(ChatReasoningEffort.Max, ThinkingLevel.Parse("MAX"));
        Assert.Equal(ChatReasoningEffort.None, ThinkingLevel.Parse("none"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("medium")]
    public void RejectsUnsupportedLevels(string value)
    {
        Assert.Throws<ArgumentException>(() => ThinkingLevel.Parse(value));
    }
}
