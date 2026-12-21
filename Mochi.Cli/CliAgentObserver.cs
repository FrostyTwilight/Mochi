using Mochi.Client.Agents;
using Mochi.Protocol.Events;

namespace Mochi.Cli
{
    internal sealed class CliAgentObserver : IAgentObserver
    {
        private bool _lineOpen;

        public bool WroteText { get; private set; }

        public ValueTask OnEventAsync(AgentEvent agentEvent)
        {
            if (agentEvent.Kind == AgentEventKind.StepStarted)
            {
                EndTextLine();
            }
            else if (agentEvent.Kind == AgentEventKind.BackendEvent &&
                agentEvent.BackendEvent is { } backendEvent)
            {
                if (backendEvent.Kind == GlobalEvent.EventKind.MessageChunkAppended &&
                    backendEvent.Chunk is { } chunk &&
                    !string.IsNullOrEmpty(chunk.ChunkContent))
                {
                    Console.Write(chunk.ChunkContent);
                    WroteText = true;
                    _lineOpen = true;
                }
            }
            else if (agentEvent.Kind == AgentEventKind.ToolCallDecided &&
                agentEvent.ToolCall is { } call)
            {
                Console.Error.WriteLine(
                    $"tool {call.Name}: {agentEvent.Decision?.Kind}");
            }
            else if (agentEvent.Kind == AgentEventKind.ToolCallCancelled &&
                agentEvent.ToolCall is { } cancelled)
            {
                Console.Error.WriteLine($"tool {cancelled.Name}: cancelled");
            }
            else if (agentEvent.Kind is AgentEventKind.RunCompleted or
                AgentEventKind.RunFailed or AgentEventKind.RunCancelled)
            {
                EndTextLine();
            }

            return ValueTask.CompletedTask;
        }

        private void EndTextLine()
        {
            if (_lineOpen)
            {
                Console.WriteLine();
                _lineOpen = false;
            }
        }
    }
}
