using Mochi.Client.Agents;

namespace Mochi.Cli
{
    internal sealed class CliAgentObserver : IAgentObserver
    {
        private bool _lineOpen;
        private bool _reasoningLineOpen;

        public bool WroteText { get; private set; }

        public ValueTask OnEventAsync(AgentEvent agentEvent)
        {
            if (agentEvent.Kind == AgentEventKind.StepStarted)
            {
                EndTextLine();
                EndReasoningLine();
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
                AgentEventKind.RunFailed or AgentEventKind.RunCancelled or
                AgentEventKind.RunPaused)
            {
                EndTextLine();
                EndReasoningLine();
            }

            return ValueTask.CompletedTask;
        }

        public ValueTask OnChunkAsync(AgentChunk chunk,
            CancellationToken cancellationToken)
        {
            if (!string.IsNullOrEmpty(chunk.ReasoningContent))
            {
                EndTextLine();
                if (!_reasoningLineOpen)
                {
                    Console.Error.Write("[thinking] ");
                    _reasoningLineOpen = true;
                }
                Console.Error.Write(chunk.ReasoningContent);
                Console.Error.Flush();
            }

            if (!string.IsNullOrEmpty(chunk.Content))
            {
                EndReasoningLine();
                Console.Write(chunk.Content);
                Console.Out.Flush();
                WroteText = true;
                _lineOpen = true;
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

        private void EndReasoningLine()
        {
            if (_reasoningLineOpen)
            {
                Console.Error.WriteLine();
                _reasoningLineOpen = false;
            }
        }
    }
}
