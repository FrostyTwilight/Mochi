using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.Client.Agents;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.ViewModels;

/// <summary>Conversation history and the real DeepSeek Agent loop for one chat turn.</summary>
public sealed class ChatViewModel : ObservableObject, IAsyncDisposable
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;
    private readonly DialogCoordinator _dialogs;
    private readonly IAgentChatService _agentChat;
    private string? _selectedConversationId;
    private bool _isReplying;
    private CancellationTokenSource? _replyCancellation;
    private CancellationTokenSource? _loadCancellation;
    private int _loadVersion;
    private string? _replyConversationId;
    private MessageViewModel? _pendingAssistant;
    private string _streamingContent = "";
    private string _streamingReasoning = "";
    private bool _reasoningNeedsSeparator;
    private int _streamingStep = -1;
    private string _statusText = "";
    private bool _hasMessages;
    private bool _isLoadingMessages;

    public ChatViewModel(WorkbenchStore store, WorkbenchBus bus, DialogCoordinator dialogs,
        IAgentChatService? agentChat = null)
    {
        _store = store;
        _bus = bus;
        _dialogs = dialogs;
        _agentChat = agentChat ?? new AgentChatService();
        QuickAskCommand = new RelayCommand<string?>(prompt =>
        {
            if (prompt is not null)
            {
                _bus.RequestQuickAsk(prompt);
            }
        });
        TogglePinCurrentCommand = new RelayCommand(TogglePinCurrent);
        RenameCurrentCommand = new AsyncRelayCommand(RenameCurrentAsync);
        DeleteCurrentCommand = new AsyncRelayCommand(DeleteCurrentAsync);
    }

    public ObservableCollection<MessageViewModel> Messages { get; } = [];
    public IRelayCommand<string?> QuickAskCommand { get; }
    public IRelayCommand TogglePinCurrentCommand { get; }
    public IAsyncRelayCommand RenameCurrentCommand { get; }
    public IAsyncRelayCommand DeleteCurrentCommand { get; }
    public bool IsReplying => _isReplying;
    public bool HasMessages
    {
        get => _hasMessages;
        private set
        {
            if (SetProperty(ref _hasMessages, value))
            {
                OnPropertyChanged(nameof(ShowEmpty));
            }
        }
    }

    public bool IsLoadingMessages
    {
        get => _isLoadingMessages;
        private set
        {
            if (SetProperty(ref _isLoadingMessages, value))
            {
                OnPropertyChanged(nameof(ShowEmpty));
            }
        }
    }

    public bool ShowEmpty => !HasMessages && !IsLoadingMessages;
    public bool IsStatusVisible => _isReplying && _selectedConversationId == _replyConversationId;
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    public Conversation? CurrentConversation()
    {
        if (_selectedConversationId is null)
        {
            return null;
        }

        return _store.Data.Conversations.FirstOrDefault(c => c.Id == _selectedConversationId);
    }

    public void OpenConversation(string id)
    {
        if (_store.Data.Conversations.All(c => c.Id != id))
        {
            _bus.Notify("找不到这个会话。", error: true);
            return;
        }

        if (_selectedConversationId != id)
        {
            _replyCancellation?.Cancel();
        }

        _selectedConversationId = id;
        Refresh();
    }

    public void NewConversation()
    {
        var current = CurrentConversation();
        if (current is not null && current.BackendSessionId is null && current.Title == "新对话")
        {
            Refresh();
            return;
        }

        var reusable = _store.Data.Conversations
            .Where(c => c.BackendSessionId is null && c.Title == "新对话")
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefault();
        _selectedConversationId = (reusable ?? _store.CreateConversation()).Id;
        _bus.ConversationsUpdated();
        Refresh();
    }

    public void Refresh()
    {
        var conversation = CurrentConversation();
        _loadVersion++;
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = null;

        if (conversation is not null && _isReplying && _replyConversationId == conversation.Id)
        {
            IsLoadingMessages = false;
            OnPropertyChanged(nameof(IsStatusVisible));
            return;
        }

        Messages.Clear();
        if (conversation is null || string.IsNullOrWhiteSpace(conversation.BackendSessionId))
        {
            IsLoadingMessages = false;
            HasMessages = false;
            OnPropertyChanged(nameof(IsStatusVisible));
            return;
        }

        var version = _loadVersion;
        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        IsLoadingMessages = true;
        HasMessages = false;
        _ = LoadMessagesAsync(conversation.Id, conversation.BackendSessionId, version, cancellation);
        OnPropertyChanged(nameof(IsStatusVisible));
    }

    private async Task LoadMessagesAsync(string conversationId, string backendSessionId,
        int version, CancellationTokenSource cancellation)
    {
        try
        {
            var history = await _agentChat.GetMessagesAsync(
                backendSessionId, _store.Data.Settings, cancellation.Token);
            if (version != _loadVersion || cancellation.IsCancellationRequested ||
                _selectedConversationId != conversationId)
            {
                return;
            }

            Messages.Clear();
            foreach (var message in history)
            {
                Messages.Add(new MessageViewModel(message, _store.Data.Settings));
            }

            HasMessages = Messages.Count > 0;
            IsLoadingMessages = false;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (version != _loadVersion)
            {
                return;
            }

            IsLoadingMessages = false;
            HasMessages = Messages.Count > 0;
            _bus.Notify("加载会话消息失败：" + FirstLine(exception.Message), error: true);
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, cancellation))
            {
                _loadCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    public async Task SendMessageAsync(string prompt)
    {
        if (_isReplying)
        {
            return;
        }

        var conversation = CurrentConversation() ?? _store.CreateConversation();
        _selectedConversationId = conversation.Id;
        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        _loadCancellation = null;
        _loadVersion++;
        IsLoadingMessages = false;
        _store.RecordPromptSent(conversation.Id, prompt);
        var settings = _store.Data.Settings;
        Messages.Add(new MessageViewModel(new ChatMessage
        {
            Role = "user",
            Content = prompt,
            Origin = "local",
            CreatedAt = DateTimeOffset.Now
        }, settings));
        _isReplying = true;
        OnPropertyChanged(nameof(IsReplying));
        _replyCancellation?.Dispose();
        _replyCancellation = new CancellationTokenSource();
        _replyConversationId = conversation.Id;
        _pendingAssistant = new MessageViewModel(new ChatMessage
        {
            Role = "assistant",
            Origin = "deepseek",
            CreatedAt = DateTimeOffset.Now
        }, settings);
        _streamingContent = "";
        _streamingReasoning = "";
        _reasoningNeedsSeparator = false;
        _streamingStep = -1;
        SetActivity("正在连接 DeepSeek Agent…");
        Messages.Add(_pendingAssistant);
        HasMessages = true;
        _bus.ConversationsUpdated();
        _bus.WorkUpdated();

        try
        {
            var result = await _agentChat.RunAsync(conversation.BackendSessionId, prompt,
                _store.Data.Settings, new ChatAgentObserver(this), OnChunk, _replyCancellation.Token);
            var stillExists = _store.Data.Conversations.Any(c => c.Id == conversation.Id);
            if (stillExists && !string.IsNullOrWhiteSpace(result.SessionId))
            {
                _store.SetBackendSessionId(conversation.Id, result.SessionId);
            }

            var finalText = _streamingContent.Trim();
            if (finalText.Length == 0)
            {
                finalText = result.Text?.Trim() ?? "";
            }

            ChatMessage? completed = null;
            switch (result.Outcome)
            {
                case AgentRunOutcome.Completed when stillExists:
                    completed = CreateAssistantMessage(
                        finalText.Length > 0 ? finalText : "DeepSeek 返回了空回复。", "deepseek");
                    break;
                case AgentRunOutcome.Cancelled when stillExists:
                    MarkRunningToolsCancelled();
                    completed = CreateAssistantMessage("已停止这次回复。", "local");
                    break;
                case AgentRunOutcome.Failed:
                    _bus.Notify("对话失败：" + FirstLine(result.Error?.Message ?? "未知错误"), error: true);
                    break;
                case AgentRunOutcome.MaxStepsReached when stillExists:
                    completed = CreateAssistantMessage(
                        finalText.Length > 0 ? finalText : $"已达到最大步数（{result.Steps} 步），本轮已暂停。",
                        "deepseek");
                    break;
                case AgentRunOutcome.Paused when stillExists:
                    completed = CreateAssistantMessage(
                        finalText.Length > 0 ? finalText : "Agent 已暂停。", "deepseek");
                    break;
            }

            if (completed is not null)
            {
                _store.TouchConversation(conversation.Id);
                CompletePending(conversation.Id, completed);
            }
        }
        catch (OperationCanceledException)
        {
            if (_store.Data.Conversations.Any(c => c.Id == conversation.Id))
            {
                _store.TouchConversation(conversation.Id);
                MarkRunningToolsCancelled();
                CompletePending(conversation.Id, CreateAssistantMessage("已停止这次回复。", "local"));
            }
        }
        catch (Exception exception)
        {
            Trace.TraceError("Agent chat failed: " + exception);
            _bus.Notify("对话失败：" + FirstLine(exception.Message), error: true);
        }
        finally
        {
            _isReplying = false;
            OnPropertyChanged(nameof(IsReplying));
            if (_selectedConversationId == conversation.Id && _pendingAssistant is not null)
            {
                Messages.Remove(_pendingAssistant);
                HasMessages = Messages.Count > 0;
            }

            _pendingAssistant = null;
            _replyConversationId = null;
            _streamingContent = "";
            _streamingReasoning = "";
            _reasoningNeedsSeparator = false;
            _replyCancellation?.Dispose();
            _replyCancellation = null;
            StatusText = "";
            OnPropertyChanged(nameof(IsStatusVisible));
            _bus.ConversationsUpdated();
            _bus.WorkUpdated();
        }
    }

    private ChatMessage CreateAssistantMessage(string content, string origin) => new()
    {
        Role = "assistant",
        Content = content,
        Origin = origin,
        Reasoning = ReasoningSnapshot(),
        ToolCalls = [.. SnapshotToolCalls()],
        CreatedAt = DateTimeOffset.Now
    };

    private void CompletePending(string conversationId, ChatMessage message)
    {
        if (_selectedConversationId != conversationId)
        {
            return;
        }

        if (_pendingAssistant is not null)
        {
            Messages.Remove(_pendingAssistant);
        }

        Messages.Add(new MessageViewModel(message, _store.Data.Settings));
        HasMessages = Messages.Count > 0;
    }

    private void MarkRunningToolsCancelled()
    {
        if (_pendingAssistant is null)
        {
            return;
        }

        foreach (var toolCall in _pendingAssistant.ToolCalls.Where(call => call.Status == "running"))
        {
            toolCall.Status = "cancelled";
        }
    }

    public void CancelReply() => _replyCancellation?.Cancel();

    public void ApplyDisplaySettings()
    {
        foreach (var message in Messages)
        {
            message.ApplyDisplaySettings(_store.Data.Settings);
        }
    }

    public async ValueTask DisposeAsync()
    {
        _replyCancellation?.Cancel();
        _loadCancellation?.Cancel();
        if (_agentChat is IAsyncDisposable disposable)
        {
            await disposable.DisposeAsync();
        }
    }

    public void TogglePinCurrent()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        _store.TogglePinConversation(conversation.Id);
        _bus.ConversationsUpdated();
        _bus.Notify(conversation.IsPinned ? "会话已置顶" : "已取消置顶");
    }

    public async Task RenameCurrentAsync()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        var conversationId = conversation.Id;
        var title = await _dialogs.PromptAsync("重命名会话", "", conversation.Title, "会话名称", "保存名称");
        if (title is null)
        {
            return;
        }

        _store.RenameConversation(conversationId, title);
        _bus.ConversationsUpdated();
        _bus.Notify("会话已重命名");
    }

    public async Task DeleteCurrentAsync()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        var conversationId = conversation.Id;
        var backendSessionId = conversation.BackendSessionId;
        var confirmed = await _dialogs.ConfirmAsync("销毁这个会话？",
            $"“{conversation.Title}”的后端消息和会话记录将被永久删除。\n\n已经保存的原始记录不会受到影响。",
            "删除会话", danger: true);
        if (!confirmed)
        {
            return;
        }

        _replyCancellation?.Cancel();
        _store.DeleteConversation(conversationId);
        if (_selectedConversationId == conversationId)
        {
            _selectedConversationId = _store.SearchConversations().FirstOrDefault()?.Id;
        }

        Refresh();
        _bus.ConversationsUpdated();
        _bus.Notify("会话已销毁");
        if (backendSessionId is not null)
        {
            _ = DeleteBackendSessionAsync(backendSessionId);
        }

        if (_selectedConversationId is null)
        {
            _bus.Navigate(AppView.Home);
        }
    }

    private async Task DeleteBackendSessionAsync(string backendSessionId)
    {
        try
        {
            await _agentChat.DeleteBackendSessionAsync(backendSessionId, _store.Data.Settings);
        }
        catch (Exception exception)
        {
            _bus.Notify("本地会话已删除；后端会话清理失败：" + FirstLine(exception.Message), error: true);
        }
    }

    private ValueTask OnChunk(AgentChunk chunk, CancellationToken _) => new(ApplyChunkAsync(chunk));

    private async Task ApplyChunkAsync(AgentChunk chunk)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            ApplyChunk(chunk);
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(() => ApplyChunk(chunk));
        }
    }

    private void ApplyChunk(AgentChunk chunk)
    {
        if (chunk.Step != _streamingStep)
        {
            _streamingStep = chunk.Step;
            _streamingContent = "";
            _reasoningNeedsSeparator = _streamingReasoning.Length > 0;
        }

        if (!string.IsNullOrEmpty(chunk.ReasoningContent) && _pendingAssistant is not null)
        {
            if (_reasoningNeedsSeparator)
            {
                _streamingReasoning += "\n\n";
                _reasoningNeedsSeparator = false;
            }

            _streamingReasoning += chunk.ReasoningContent;
            _pendingAssistant.Reasoning = _streamingReasoning;
        }

        if (!string.IsNullOrEmpty(chunk.Content) && _pendingAssistant is not null)
        {
            _streamingContent += chunk.Content;
            _pendingAssistant.Content = _streamingContent;
        }
    }

    private async ValueTask HandleEventAsync(AgentEvent agentEvent)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            HandleAgentEvent(agentEvent);
        }
        else
        {
            await Dispatcher.UIThread.InvokeAsync(() => HandleAgentEvent(agentEvent));
        }
    }

    private void HandleAgentEvent(AgentEvent agentEvent)
    {
        switch (agentEvent.Kind)
        {
            case AgentEventKind.ToolCallDecided when agentEvent.ToolCall is not null:
                var decided = GetOrAddToolCall(agentEvent.ToolCall);
                if (decided is null)
                {
                    return;
                }

                decided.Arguments = agentEvent.ToolCall.Arguments;
                switch (agentEvent.Decision?.Kind)
                {
                    case ToolDecisionKind.Deny:
                        decided.Status = "denied";
                        break;
                    case ToolDecisionKind.ExternalResult:
                        decided.Result = agentEvent.Decision.Content;
                        decided.Status = "completed";
                        break;
                    default:
                        decided.Status = "running";
                        break;
                }

                SetActivity($"工具 {agentEvent.ToolCall.Name} · {DecisionLabel(agentEvent.Decision?.Kind)}");
                break;
            case AgentEventKind.ToolCallCompleted when agentEvent.ToolCall is not null:
                var completed = GetOrAddToolCall(agentEvent.ToolCall);
                if (completed is null)
                {
                    return;
                }

                completed.Arguments = agentEvent.ToolCall.Arguments;
                if (completed.Status != "denied")
                {
                    completed.Status = "completed";
                }

                completed.Result = agentEvent.ToolResult?.Content;
                SetActivity($"工具 {agentEvent.ToolCall.Name} 已完成");
                break;
            case AgentEventKind.ToolCallCancelled when agentEvent.ToolCall is not null:
                var cancelled = GetOrAddToolCall(agentEvent.ToolCall);
                if (cancelled is null)
                {
                    return;
                }

                cancelled.Arguments = agentEvent.ToolCall.Arguments;
                cancelled.Result = agentEvent.ToolResult?.Content;
                cancelled.Status = "cancelled";
                SetActivity($"工具 {agentEvent.ToolCall.Name} 已取消");
                break;
            case AgentEventKind.RunStarted:
                SetActivity("Agent 正在启动…");
                break;
            case AgentEventKind.StepStarted:
                SetActivity($"Agent 第 {agentEvent.Step} 步 · 正在思考…");
                break;
            case AgentEventKind.RunCompleted:
                SetActivity("回复完成");
                break;
            case AgentEventKind.RunFailed:
                SetActivity("Agent 运行失败");
                break;
            case AgentEventKind.RunCancelled:
                SetActivity("已停止");
                break;
            case AgentEventKind.RunPaused:
                SetActivity("Agent 已暂停");
                break;
        }
    }

    private ToolCallViewModel? GetOrAddToolCall(AgentToolCall call)
    {
        if (_pendingAssistant is null)
        {
            return null;
        }

        var viewModel = _pendingAssistant.ToolCalls.FirstOrDefault(item => item.Id == call.Id);
        if (viewModel is null)
        {
            viewModel = new ToolCallViewModel(call.Id, call.Name, call.Arguments);
            _pendingAssistant.ToolCalls.Add(viewModel);
        }

        return viewModel;
    }

    private static string DecisionLabel(ToolDecisionKind? kind) => kind switch
    {
        ToolDecisionKind.Run => "运行",
        ToolDecisionKind.Deny => "拒绝",
        ToolDecisionKind.ExternalResult => "外部结果",
        _ => "处理中"
    };

    private string ReasoningSnapshot() => _streamingReasoning.Trim();

    private IReadOnlyList<ChatToolCall> SnapshotToolCalls() =>
        _pendingAssistant?.ToolCalls.Select(call => call.ToModel()).ToArray() ?? [];

    private void SetActivity(string text)
    {
        StatusText = text;
        OnPropertyChanged(nameof(IsStatusVisible));
    }

    private static string FirstLine(string message)
    {
        var line = message.Replace("\r", "").Split('\n')[0].Trim();
        return line.Length > 160 ? line[..159] + "…" : line;
    }

    private sealed class ChatAgentObserver(ChatViewModel viewModel) : IAgentObserver
    {
        public ValueTask OnEventAsync(AgentEvent agentEvent) => viewModel.HandleEventAsync(agentEvent);
    }
}
