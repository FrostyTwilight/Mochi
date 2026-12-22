using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.ViewModels;

public sealed class MessageViewModel : ObservableObject
{
    private bool _showReasoning;
    private bool _showToolCalls;
    private string _content;
    private string _reasoning;
    private bool _isReasoningExpanded = true;

    public MessageViewModel(ChatMessage message, WorkbenchSettings settings)
    {
        _content = message.Content;
        _reasoning = message.Reasoning ?? "";
        _showReasoning = settings.ShowReasoning;
        _showToolCalls = settings.ShowToolCalls;
        IsUser = message.Role == "user";
        IsAssistant = !IsUser;
        OriginLabel = message.Origin == "deepseek" ? "DeepSeek Agent" : "本地说明";
        TimeText = message.CreatedAt.ToString("HH:mm");
        foreach (var toolCall in message.ToolCalls)
        {
            ToolCalls.Add(new ToolCallViewModel(toolCall));
        }

        ToolCalls.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasToolCalls));
            OnPropertyChanged(nameof(IsToolCallsVisible));
        };
    }

    public ObservableCollection<ToolCallViewModel> ToolCalls { get; } = [];
    public bool IsUser { get; }
    public bool IsAssistant { get; }
    public string RoleLabel => IsUser ? "你" : "Mochi";
    public string OriginLabel { get; }
    public string TimeText { get; }
    public bool HasReasoning => !string.IsNullOrWhiteSpace(_reasoning);
    public bool IsReasoningVisible => _showReasoning && HasReasoning;
    public bool HasToolCalls => ToolCalls.Count > 0;
    public bool IsToolCallsVisible => _showToolCalls && HasToolCalls;

    public bool IsReasoningExpanded
    {
        get => _isReasoningExpanded;
        set => SetProperty(ref _isReasoningExpanded, value);
    }

    public string Reasoning
    {
        get => _reasoning;
        set
        {
            if (SetProperty(ref _reasoning, value ?? ""))
            {
                OnPropertyChanged(nameof(HasReasoning));
                OnPropertyChanged(nameof(IsReasoningVisible));
            }
        }
    }

    public string Content
    {
        get => _content;
        set => SetProperty(ref _content, value);
    }

    public void ApplyDisplaySettings(WorkbenchSettings settings)
    {
        _showReasoning = settings.ShowReasoning;
        _showToolCalls = settings.ShowToolCalls;
        OnPropertyChanged(nameof(IsReasoningVisible));
        OnPropertyChanged(nameof(IsToolCallsVisible));
        foreach (var toolCall in ToolCalls)
        {
            toolCall.RefreshTheme();
        }
    }
}
