using Mochi.Backend.Services;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class BackendOutputServiceTests
{
    [Fact]
    public async Task ConcurrentEventsAndResultsAreWrittenAsWholeFrames()
    {
        using var writer = new StringWriter();
        var output = new BackendOutputService();
        output.Attach(writer);
        var events = new GlobalEventService(output);
        events.SetHumanReadable(false);

        var cancellationToken = TestContext.Current.CancellationToken;
        var tasks = new List<Task>();
        for (var i = 0; i < 100; i++)
        {
            var value = i;
            tasks.Add(Task.Run(() => output.WriteResult(value), cancellationToken));
            tasks.Add(Task.Run(() => events.Publish(new GlobalEvent
            {
                Kind = GlobalEvent.EventKind.MessageAppended,
                SessionId = value.ToString()
            }), cancellationToken));
        }
        await Task.WhenAll(tasks);

        var lines = writer.ToString().Split(
            Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(200, lines.Length);
        var resultCount = 0;
        var eventCount = 0;
        foreach (var line in lines)
        {
            using var document = JsonDocument.Parse(line);
            var type = document.RootElement.GetProperty("type").GetString();
            if (type == BackendMessageTypes.Result)
            {
                resultCount++;
            }
            else if (type == BackendMessageTypes.Event)
            {
                eventCount++;
            }
            else
            {
                Assert.Fail($"Unexpected message type '{type}'.");
            }
        }
        Assert.Equal(100, resultCount);
        Assert.Equal(100, eventCount);
    }
}
