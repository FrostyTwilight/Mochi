using DeepSeek.Chat;
using Mochi.Backend.Commands;
using Mochi.Backend.Commands.Host;
using Mochi.Backend.Commands.Sessions;
using Mochi.Protocol.Sessions;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class CommandArgumentParserTests
{
    [Fact]
    public void ParsesRequiredOptionalAndDefaultArguments()
    {
        var chat = (TemporaryChatArgs)CommandArgumentParser.Parse(
            typeof(TemporaryChatArgs), ["hello"]);
        Assert.Equal("hello", chat.Prompt);
        Assert.Equal(ChatReasoningEffort.Low, chat.Thinking);

        var high = (TemporaryChatArgs)CommandArgumentParser.Parse(
            typeof(TemporaryChatArgs), ["hello", "HIGH"]);
        Assert.Equal(ChatReasoningEffort.High, high.Thinking);

        var frame = (QueueRunFrameArgs)CommandArgumentParser.Parse(
            typeof(QueueRunFrameArgs), []);
        Assert.Equal(ChatReasoningEffort.Low, frame.Thinking);

        var max = (QueueRunFrameArgs)CommandArgumentParser.Parse(
            typeof(QueueRunFrameArgs), ["max"]);
        Assert.Equal(ChatReasoningEffort.Max, max.Thinking);
    }

    [Fact]
    public void ParsesScalarAndRemainingArguments()
    {
        var messages = (GetMessagesArgs)CommandArgumentParser.Parse(
            typeof(GetMessagesArgs), ["2", "10"]);
        Assert.Equal(2, messages.Skip);
        Assert.Equal(10, messages.Count);

        var toolcalls = (RunToolcallArgs)CommandArgumentParser.Parse(
            typeof(RunToolcallArgs), ["first", "second"]);
        Assert.Equal(["first", "second"], toolcalls.ToolCallIds);
    }

    [Fact]
    public void ParsesJsonArgument()
    {
        var metadata = new SessionMetadata
        {
            SessionId = Guid.NewGuid().ToString("N"),
            SummaryName = "Garden",
            CreatedAt = 123
        };

        var arguments = (SetMetadataArgs)CommandArgumentParser.Parse(
            typeof(SetMetadataArgs), [JsonSerializer.Serialize(metadata)]);

        Assert.Equal(metadata.SessionId, arguments.Metadata.SessionId);
        Assert.Equal(metadata.SummaryName, arguments.Metadata.SummaryName);
        Assert.Equal(metadata.CreatedAt, arguments.Metadata.CreatedAt);
    }

    [Fact]
    public void RejectsWrongArgumentCountAndInvalidEnums()
    {
        Assert.Throws<ArgumentException>(() => CommandArgumentParser.Parse(
            typeof(TemporaryChatArgs), []));
        Assert.Throws<ArgumentException>(() => CommandArgumentParser.Parse(
            typeof(TemporaryChatArgs), ["hello", "high", "extra"]));
        Assert.Throws<ArgumentException>(() => CommandArgumentParser.Parse(
            typeof(NoArguments), ["extra"]));
        Assert.Throws<ArgumentException>(() => CommandArgumentParser.Parse(
            typeof(TemporaryChatArgs), ["hello", "medium"]));
        Assert.Throws<ArgumentException>(() => CommandArgumentParser.Parse(
            typeof(TemporaryChatArgs), ["hello", "0"]));
    }
}
