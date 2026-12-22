using Mochi.Backend.Services.Scoped.Sessions;

namespace Mochi.Backend.Commands.Sessions
{
    internal sealed record DeleteMessagesFromArgs(long MessageId);

    [Command("DeleteMessagesFrom", Hot = true)]
    internal class DeleteMessagesFromCommand(
        SessionMessageManagerService _messages,
        ChatHistoryService _history,
        ChatFrameService _frames,
        AgentLoopService _agent,
        ConversationActivityService _activity,
        ToolcallService _tools,
        SessionMetadataService _metadata
        ) : CommandBase<DeleteMessagesFromArgs>
    {
        public override async Task<object?> Execute(DeleteMessagesFromArgs args,
            TextWriter err, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_frames.GetStatus().IsRunning)
            {
                throw new InvalidOperationException(
                    "The chat frame is still running.");
            }
            if (_activity.IsCompacting)
            {
                throw new InvalidOperationException(
                    "The conversation is being compacted.");
            }
            if (_agent.HasActiveRun)
            {
                throw new InvalidOperationException(
                    "The agent run is still active.");
            }
            if (await _tools.HasRunningBatchesAsync())
            {
                throw new InvalidOperationException(
                    "A tool call batch is still running.");
            }

            var deleted = await _messages.DeleteMessagesFromAsync(args.MessageId);
            _history.Reset();
            await _metadata.SetInvalidAsync(false);
            return deleted;
        }
    }
}
