using DeepSeek.Chat;
using Mochi.Backend.Services.Tools;
using Mochi.Protocol.Agents;
using Mochi.Protocol.Backend;
using Mochi.Protocol.Events;
using Mochi.Protocol.Messages;
using System.Threading.Channels;

namespace Mochi.Backend.Services.Scoped.Sessions
{
    internal sealed class AgentLoopService(
        SessionMessageManagerService _messages,
        ChatFrameService _frames,
        ToolcallService _tools,
        GlobalEventService _events,
        ToolRegistry _registry)
    {
        private readonly HashSet<string> _allowedTools = new(StringComparer.Ordinal);
        private readonly HashSet<string> _deniedTools = new(StringComparer.Ordinal);
        private RunState? _run;
        private bool _pauseRequested;
        private bool _paused;

        public bool RequestPause()
        {
            if (_run is null)
            {
                return false;
            }
            if (!_paused)
            {
                _pauseRequested = true;
            }
            return true;
        }

        public AgentToolDefaults GetToolDefaults()
        {
            return new()
            {
                Allow = [.. _allowedTools.Order(StringComparer.Ordinal)],
                Deny = [.. _deniedTools.Order(StringComparer.Ordinal)]
            };
        }

        public AgentToolDefaults SetToolDefaults(AgentToolDefaults defaults)
        {
            ValidateToolNames(defaults.Allow);
            ValidateToolNames(defaults.Deny);
            _allowedTools.Clear();
            _allowedTools.UnionWith(defaults.Allow);
            _deniedTools.Clear();
            _deniedTools.UnionWith(defaults.Deny);
            EnableAllowedTools();
            return GetToolDefaults();
        }

        public AgentToolDefaults SetAllowedTools(string[] toolNames)
        {
            ValidateToolNames(toolNames);
            _allowedTools.Clear();
            _allowedTools.UnionWith(toolNames);
            EnableAllowedTools();
            return GetToolDefaults();
        }

        public AgentToolDefaults SetDeniedTools(string[] toolNames)
        {
            ValidateToolNames(toolNames);
            _deniedTools.Clear();
            _deniedTools.UnionWith(toolNames);
            return GetToolDefaults();
        }

        private void EnableAllowedTools()
        {
            var names = _allowedTools
                .Where(name => !_deniedTools.Contains(name))
                .Order(StringComparer.Ordinal)
                .ToArray();
            if (names.Length > 0)
            {
                _registry.SetEnabled(names, true);
            }
        }

        private void ValidateToolNames(string[] names)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (!seen.Add(name))
                {
                    throw new InvalidOperationException(
                        $"Tool '{name}' was specified more than once.");
                }
            }

            var known = _registry.GetTools()
                .Select(tool => tool.Name)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var name in names)
            {
                if (!known.Contains(name))
                {
                    throw new InvalidOperationException(
                        $"Tool '{name}' is not registered.");
                }
            }
        }

        public async Task<AgentStepResult> StepAsync(string? prompt,
            ChatReasoningEffort thinking, int maxSteps,
            CancellationToken cancellationToken)
        {
            RunState? state = _run;
            var actions = new List<AgentToolAction>();
            try
            {
                if (state is null)
                {
                    if (maxSteps <= 0)
                    {
                        throw new ArgumentOutOfRangeException(
                            nameof(maxSteps), "MaxSteps must be positive.");
                    }
                    var stale = await _messages.GetPendingToolcallsAsync();
                    if (stale.Count > 0)
                    {
                        var cancelled = await _tools.CancelPendingAsync(
                            cancellationToken);
                        AddCancelledActions(actions, stale, cancelled);
                    }
                    if (!string.IsNullOrEmpty(prompt))
                    {
                        await _messages.AppendMessageAsync(new Message
                        {
                            Kind = Message.MessageKind.User,
                            Content = prompt
                        });
                    }
                    EnableAllowedTools();
                    state = new RunState(maxSteps, thinking);
                    _run = state;
                    _pauseRequested = false;
                    _paused = false;
                }
                else if (_paused)
                {
                    _paused = false;
                    if (!string.IsNullOrEmpty(prompt))
                    {
                        await _messages.AppendMessageAsync(new Message
                        {
                            Kind = Message.MessageKind.User,
                            Content = prompt
                        });
                    }
                }

                var pending = await _messages.GetPendingToolcallsAsync();
                if (pending.Count > 0)
                {
                    var remaining = await HandlePendingAsync(
                        pending, actions, cancellationToken);
                    if (remaining.Count > 0)
                    {
                        return BuildResult(AgentStepOutcome.WaitingForTools,
                            state, actions, remaining);
                    }
                }
                if (_pauseRequested)
                {
                    _pauseRequested = false;
                    _paused = true;
                    return BuildResult(AgentStepOutcome.Paused, state, actions);
                }

                state.Step++;
                var frame = await RunFrameAsync(state, cancellationToken);
                if (frame.Error is not null)
                {
                    _run = null;
                    return BuildResult(AgentStepOutcome.Failed, state, actions,
                        error: frame.Error);
                }
                state.LastMessage = frame.Message;

                pending = await _messages.GetPendingToolcallsAsync();
                if (pending.Count == 0)
                {
                    _run = null;
                    _pauseRequested = false;
                    _paused = false;
                    return BuildResult(AgentStepOutcome.Completed, state, actions);
                }
                if (state.Step >= state.MaxSteps)
                {
                    var cancelled = await _tools.CancelPendingAsync(
                        cancellationToken);
                    AddCancelledActions(actions, pending, cancelled);
                    _run = null;
                    _pauseRequested = false;
                    _paused = false;
                    return BuildResult(AgentStepOutcome.MaxStepsReached,
                        state, actions);
                }

                var unhandled = await HandlePendingAsync(
                    pending, actions, cancellationToken);
                if (unhandled.Count > 0)
                {
                    return BuildResult(AgentStepOutcome.WaitingForTools,
                        state, actions, unhandled);
                }
                if (_pauseRequested)
                {
                    _pauseRequested = false;
                    _paused = true;
                    return BuildResult(AgentStepOutcome.Paused, state, actions);
                }
                return BuildResult(AgentStepOutcome.Continuing, state, actions);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                _run = null;
                _pauseRequested = false;
                _paused = false;
                throw;
            }
            catch (Exception exception)
            {
                _run = null;
                _pauseRequested = false;
                _paused = false;
                return new AgentStepResult
                {
                    Outcome = AgentStepOutcome.Failed,
                    Step = state?.Step ?? 0,
                    Text = state?.LastMessage?.Content,
                    FinishReason = state?.LastMessage?.FinishReason,
                    Error = BackendError.FromException(exception),
                    ToolActions = [.. actions]
                };
            }
        }

        private async Task<List<Message>> HandlePendingAsync(
            List<Message> pending, List<AgentToolAction> actions,
            CancellationToken cancellationToken)
        {
            var unhandled = new List<Message>();
            foreach (var message in pending)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = message.ToolCallFuncName ?? "";
                if (_deniedTools.Contains(name))
                {
                    var result = await _tools.DenyAsync(
                        [message.ToolCallId!], cancellationToken);
                    actions.Add(ToAction(message, AgentToolActionKind.Deny,
                        result.Single()));
                }
                else if (_allowedTools.Contains(name))
                {
                    var result = await _tools.RunAsync(
                        [message.ToolCallId!], cancellationToken);
                    actions.Add(ToAction(message, AgentToolActionKind.Run,
                        result.Single()));
                }
                else
                {
                    unhandled.Add(message);
                }
            }
            return unhandled;
        }

        private static void AddCancelledActions(List<AgentToolAction> actions,
            List<Message> pending, Message[] cancelledResults)
        {
            var results = cancelledResults.ToDictionary(
                result => result.ToolCallId!, StringComparer.Ordinal);
            foreach (var pendingCall in pending)
            {
                if (results.TryGetValue(pendingCall.ToolCallId!, out var result))
                {
                    actions.Add(ToAction(
                        pendingCall, AgentToolActionKind.Cancelled, result));
                }
            }
        }

        private static AgentToolAction ToAction(Message toolcall,
            AgentToolActionKind kind, Message result)
        {
            return new AgentToolAction
            {
                ToolCallId = toolcall.ToolCallId!,
                ToolName = toolcall.ToolCallFuncName ?? "",
                ToolArguments = toolcall.ToolCallFuncArgs ?? "",
                Kind = kind,
                Result = result
            };
        }

        private static AgentStepResult BuildResult(AgentStepOutcome outcome,
            RunState state, List<AgentToolAction> actions,
            List<Message>? pending = null,
            BackendError? error = null)
        {
            return new AgentStepResult
            {
                Outcome = outcome,
                Step = state.Step,
                Text = state.LastMessage?.Content,
                FinishReason = state.LastMessage?.FinishReason,
                Error = error,
                PendingToolCalls = pending?.ToArray() ?? [],
                ToolActions = [.. actions]
            };
        }

        private async Task<FrameResult> RunFrameAsync(RunState state,
            CancellationToken cancellationToken)
        {
            var channel = Channel.CreateUnbounded<GlobalEvent>(
                new UnboundedChannelOptions
                {
                    SingleReader = true,
                    SingleWriter = false,
                    AllowSynchronousContinuations = false
                });
            var sessionId = _messages.SessionId;
            using var subscription = _events.Subscribe(ev =>
            {
                if (ev.SessionId == sessionId)
                {
                    channel.Writer.TryWrite(ev);
                }
            });

            await _frames.QueueRunFrameAsync(state.Thinking, cancellationToken);
            long? assistantMessageId = null;
            await foreach (var ev in channel.Reader.ReadAllAsync(cancellationToken))
            {
                if (ev.Kind == GlobalEvent.EventKind.MessageAppended &&
                    ev.Message is { Kind: Message.MessageKind.Assistant } assistant)
                {
                    assistantMessageId = assistant.Id;
                }
                else if (ev.Kind == GlobalEvent.EventKind.ChatFrameFailed)
                {
                    return new FrameResult(null, ev.Error ??
                        BackendError.FromException(
                            new InvalidOperationException(
                                "The backend reported a chat frame failure " +
                                "without details.")));
                }
                else if (ev.Kind == GlobalEvent.EventKind.ChatFrameFinished)
                {
                    if (assistantMessageId is not { } messageId)
                    {
                        return new FrameResult(null, null);
                    }
                    return new FrameResult(
                        await _messages.GetMessageByIdAsync(messageId), null);
                }
            }
            throw new InvalidOperationException(
                "The chat frame event stream ended unexpectedly.");
        }

        private sealed class RunState(int maxSteps, ChatReasoningEffort thinking)
        {
            public int MaxSteps { get; } = maxSteps;
            public ChatReasoningEffort Thinking { get; } = thinking;
            public int Step { get; set; }
            public Message? LastMessage { get; set; }
        }

        private sealed record FrameResult(Message? Message,
            BackendError? Error);
    }
}
