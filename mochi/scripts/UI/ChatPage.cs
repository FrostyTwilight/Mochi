using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Mochi.Client.Agents;
using Mochi.Frontend.Core;
using Mochi.Services;

namespace Mochi.UI;

/// <summary>Conversation history and the real DeepSeek Agent loop for one chat turn.</summary>
public partial class ChatPage : VBoxContainer
{
    private WorkbenchStore _store = null!;
    private WorkbenchBus _bus = null!;
    private DialogCoordinator _dialogs = null!;
    private readonly AgentChatService _agentChat = new();
    private PackedScene _messageBubbleScene = null!;
    private string? _selectedConversationId;
    private bool _isReplying;
    private CancellationTokenSource? _replyCancellation;
    private ChatMessage? _pendingAssistant;
    private MessageBubble? _liveBubble;
    private string _streamingContent = "";
    private int _streamingStep = -1;
    private CenterContainer _emptyPanel = null!;
    private ScrollContainer _scroll = null!;
    private VBoxContainer _messageList = null!;
    private Label _agentStatusLabel = null!;

    public bool IsReplying => _isReplying;

    public Conversation? CurrentConversation()
    {
        if (_selectedConversationId is null)
        {
            return null;
        }

        return _store.Data.Conversations.FirstOrDefault(c => c.Id == _selectedConversationId);
    }

    public void Initialize(WorkbenchStore store, WorkbenchBus bus, DialogCoordinator dialogs)
    {
        _store = store;
        _bus = bus;
        _dialogs = dialogs;
        _messageBubbleScene = GD.Load<PackedScene>("res://scene/components/message_bubble.tscn");
        _emptyPanel = GetNode<CenterContainer>("EmptyChatPanel");
        _scroll = GetNode<ScrollContainer>("ChatScroll");
        _messageList = GetNode<VBoxContainer>("ChatScroll/ChatCenter/ChatMessageList");
        _agentStatusLabel = GetNode<Label>("AgentStatusLabel");
        foreach (var path in new[]
                 {
                     "EmptyChatPanel/Hero/Suggestions/QuickPrompt1",
                     "EmptyChatPanel/Hero/Suggestions/QuickPrompt2",
                     "EmptyChatPanel/Hero/Suggestions/QuickPrompt3"
                 })
        {
            var button = GetNode<Button>(path);
            button.Pressed += () => _bus.RequestQuickAsk(button.Text);
        }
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
        if (current is not null && current.Messages.Count == 0 && current.Title == "新对话")
        {
            Refresh();
            return;
        }

        var reusable = _store.Data.Conversations
            .Where(c => c.Messages.Count == 0 && c.Title == "新对话")
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefault();
        _selectedConversationId = (reusable ?? _store.CreateConversation()).Id;
        _bus.ConversationsUpdated();
        Refresh();
    }

    public void Refresh()
    {
        var conversation = CurrentConversation();
        var hasMessages = (conversation is not null && conversation.Messages.Count > 0) || _pendingAssistant is not null;
        _emptyPanel.Visible = !hasMessages;
        _scroll.Visible = hasMessages;
        _agentStatusLabel.Visible = _isReplying;
        Clear(_messageList);
        _liveBubble = null;
        if (!hasMessages)
        {
            return;
        }

        foreach (var message in conversation!.Messages)
        {
            AddBubble(message);
        }

        if (_pendingAssistant is not null)
        {
            _liveBubble = AddBubble(_pendingAssistant);
        }

        Callable.From(ScrollToBottom).CallDeferred();
    }

    public async Task SendMessageAsync(string prompt)
    {
        if (_isReplying)
        {
            return;
        }

        var conversation = CurrentConversation() ?? _store.CreateConversation();
        _selectedConversationId = conversation.Id;
        _store.AddMessage(conversation.Id, "user", prompt, "local");
        _isReplying = true;
        _replyCancellation?.Dispose();
        _replyCancellation = new CancellationTokenSource();
        _pendingAssistant = new ChatMessage { Role = "assistant", Origin = "deepseek", CreatedAt = DateTimeOffset.Now };
        _streamingContent = "";
        _streamingStep = -1;
        SetActivity("正在连接 DeepSeek Agent…");
        Refresh();
        _bus.ConversationsUpdated();
        _bus.WorkUpdated();

        try
        {
            var result = await _agentChat.RunAsync(conversation.BackendSessionId, prompt,
                new ChatAgentObserver(this), OnChunk, _replyCancellation.Token);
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

            switch (result.Outcome)
            {
                case AgentRunOutcome.Completed when stillExists:
                    _store.AddMessage(conversation.Id, "assistant",
                        finalText.Length > 0 ? finalText : "DeepSeek 返回了空回复。", "deepseek");
                    break;
                case AgentRunOutcome.Cancelled when stillExists:
                    _store.AddMessage(conversation.Id, "assistant", "已停止这次回复。", "local");
                    break;
                case AgentRunOutcome.Failed:
                    _bus.Notify("对话失败：" + FirstLine(result.Error?.Message ?? "未知错误"), error: true);
                    break;
                case AgentRunOutcome.MaxStepsReached when stillExists:
                    _store.AddMessage(conversation.Id, "assistant",
                        finalText.Length > 0 ? finalText : $"已达到最大步数（{result.Steps} 步），本轮已暂停。", "deepseek");
                    break;
                case AgentRunOutcome.Paused when stillExists:
                    _store.AddMessage(conversation.Id, "assistant",
                        finalText.Length > 0 ? finalText : "Agent 已暂停。", "deepseek");
                    break;
            }
        }
        catch (OperationCanceledException)
        {
            if (_store.Data.Conversations.Any(c => c.Id == conversation.Id))
            {
                _store.AddMessage(conversation.Id, "assistant", "已停止这次回复。", "local");
            }
        }
        catch (Exception exception)
        {
            GD.PrintErr("Agent chat failed: " + exception);
            _bus.Notify("对话失败：" + FirstLine(exception.Message), error: true);
        }
        finally
        {
            _isReplying = false;
            _pendingAssistant = null;
            _liveBubble = null;
            _replyCancellation?.Dispose();
            _replyCancellation = null;
            _agentStatusLabel.Visible = false;
            Refresh();
            _bus.ConversationsUpdated();
            _bus.WorkUpdated();
        }
    }

    public void CancelReply() => _replyCancellation?.Cancel();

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

    public void RenameCurrent()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        var conversationId = conversation.Id;
        _dialogs.Prompt("重命名会话", conversation.Title, "会话名称", "保存名称", text =>
        {
            _store.RenameConversation(conversationId, text);
            Refresh();
            _bus.ConversationsUpdated();
            _bus.Notify("会话已重命名");
        });
    }

    public void DeleteCurrent()
    {
        var conversation = CurrentConversation();
        if (conversation is null)
        {
            return;
        }

        var conversationId = conversation.Id;
        var backendSessionId = conversation.BackendSessionId;
        _dialogs.Confirm("销毁这个会话？",
            $"“{conversation.Title}”里的 {conversation.Messages.Count} 条消息将被永久删除。\n\n已经保存的原始记录不会受到影响。",
            "删除会话", danger: true, () =>
            {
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
            });
    }

    private async Task DeleteBackendSessionAsync(string backendSessionId)
    {
        try
        {
            await _agentChat.DeleteBackendSessionAsync(backendSessionId);
        }
        catch (Exception exception)
        {
            _bus.Notify("本地会话已删除；后端会话清理失败：" + FirstLine(exception.Message), error: true);
        }
    }

    private MessageBubble AddBubble(ChatMessage message)
    {
        var bubble = _messageBubbleScene.Instantiate<MessageBubble>();
        _messageList.AddChild(bubble);
        bubble.Bind(message);
        return bubble;
    }

    private ValueTask OnChunk(AgentChunk chunk, CancellationToken _)
    {
        if (chunk.Step != _streamingStep)
        {
            _streamingStep = chunk.Step;
            _streamingContent = "";
        }

        if (!string.IsNullOrEmpty(chunk.Content) && _pendingAssistant is not null)
        {
            _streamingContent += chunk.Content;
            _pendingAssistant.Content = _streamingContent;
            if (_liveBubble is not null && IsInstanceValid(_liveBubble))
            {
                _liveBubble.Bind(_pendingAssistant);
            }

            Callable.From(ScrollToBottom).CallDeferred();
        }

        return ValueTask.CompletedTask;
    }

    private void SetActivity(string text)
    {
        _agentStatusLabel.Text = text;
        _agentStatusLabel.Visible = _isReplying;
    }

    private static string FirstLine(string message)
    {
        var line = message.Replace("\r", "").Split('\n')[0].Trim();
        return line.Length > 160 ? line[..159] + "…" : line;
    }

    private async void ScrollToBottom()
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!IsInstanceValid(_scroll))
        {
            return;
        }

        var scrollbar = _scroll.GetVScrollBar();
        scrollbar.Value = scrollbar.MaxValue;
    }

    private static void Clear(Node container)
    {
        foreach (var child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }

    private sealed class ChatAgentObserver(ChatPage page) : IAgentObserver
    {
        public ValueTask OnEventAsync(AgentEvent agentEvent)
        {
            switch (agentEvent.Kind)
            {
                case AgentEventKind.RunStarted:
                    page.SetActivity("Agent 正在启动…");
                    break;
                case AgentEventKind.StepStarted:
                    page.SetActivity($"Agent 第 {agentEvent.Step} 步 · 正在思考…");
                    break;
                case AgentEventKind.ToolCallDecided when agentEvent.ToolCall is not null:
                    page.SetActivity($"工具 {agentEvent.ToolCall.Name} · {agentEvent.Decision?.Kind}");
                    break;
                case AgentEventKind.ToolCallCompleted when agentEvent.ToolCall is not null:
                    page.SetActivity($"工具 {agentEvent.ToolCall.Name} 已完成");
                    break;
                case AgentEventKind.RunCompleted:
                    page.SetActivity("回复完成");
                    break;
                case AgentEventKind.RunFailed:
                    page.SetActivity("Agent 运行失败");
                    break;
                case AgentEventKind.RunCancelled:
                    page.SetActivity("已停止");
                    break;
            }

            return ValueTask.CompletedTask;
        }
    }
}
