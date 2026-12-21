using Mochi.Backend.Services;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

namespace Mochi.Backend.Tests;

internal sealed class TestEventOutput
{
    private readonly StringWriter _writer = new();
    private readonly Queue<GlobalEvent> _events = new();

    public TestEventOutput()
    {
        Output = new BackendOutputService();
        Output.Attach(_writer);
    }

    public BackendOutputService Output { get; }

    public bool TryDequeue([NotNullWhen(true)] out GlobalEvent? ev)
    {
        ReadEvents();
        return _events.TryDequeue(out ev);
    }

    public void Clear()
    {
        _writer.GetStringBuilder().Clear();
        _events.Clear();
    }

    private void ReadEvents()
    {
        var text = _writer.ToString();
        if (text.Length == 0)
        {
            return;
        }

        using var reader = new StringReader(text);
        while (BackendProtocol.ReadMessageJsonAsync(reader)
            .GetAwaiter().GetResult() is { } json)
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.GetProperty("type").GetString() != BackendMessageTypes.Event)
            {
                continue;
            }
            _events.Enqueue(root.GetProperty("event").Deserialize<GlobalEvent>()!);
        }
        _writer.GetStringBuilder().Clear();
    }
}
