using Mochi.Protocol.Events;
using System.Text.Json;

namespace Mochi.Backend.Tests;

public sealed class AttachmentTests
{
    [Fact]
    public async Task ImageAndFileMessagesReachTheModelAsContentParts()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var workspace = new TestWorkspace();
        await using var model = await FakeChatCompletionServer.StartAsync("");
        await using var backend = BackendProcess.Start(workspace, model.BaseUrl);
        await backend.SendAsync("CreateSession");
        await backend.SendAsync(
            "AddUserImage", "data:image/png;base64,AAAA");
        await backend.SendAsync("AddUserFile", "QUJD", "notes.txt");

        await backend.SendAsync("UserAsk", "describe the attachments");

        await WaitForEventAsync(backend, GlobalEvent.EventKind.ChatFrameFinished,
            cancellationToken);
        using var request = JsonDocument.Parse(model.RequestBodies[0]);
        var user = Assert.Single(request.RootElement.GetProperty("messages")
            .EnumerateArray(), message =>
                message.GetProperty("role").GetString() == "user");
        var parts = user.GetProperty("content").EnumerateArray().ToArray();
        Assert.Contains(parts, part =>
            part.GetProperty("type").GetString() == "image_url" &&
            part.GetProperty("image_url").GetProperty("url").GetString() ==
                "data:image/png;base64,AAAA");
        Assert.Contains(parts, part =>
            part.GetProperty("type").GetString() == "file" &&
            part.GetRawText().Contains("notes.txt") &&
            part.GetRawText().Contains("QUJD"));
        Assert.Contains(parts, part =>
            part.GetProperty("type").GetString() == "text" &&
            part.GetProperty("text").GetString() ==
                "describe the attachments");
    }

    private static async Task WaitForEventAsync(BackendProcess backend,
        GlobalEvent.EventKind kind, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (true)
        {
            var events = await backend.DrainEventsAsync();
            if (events.Any(x =>
                    x.GetProperty("Kind").GetInt32() == (int)kind))
            {
                return;
            }
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(
                    "The expected backend event was not observed in time.");
            }
            await Task.Delay(25, cancellationToken);
        }
    }
}
