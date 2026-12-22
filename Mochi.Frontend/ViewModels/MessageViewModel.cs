using CommunityToolkit.Mvvm.ComponentModel;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.ViewModels;

public sealed class MessageViewModel : ObservableObject
{
    private string _content;

    public MessageViewModel(ChatMessage message)
    {
        _content = message.Content;
        IsUser = message.Role == "user";
        IsAssistant = !IsUser;
        OriginLabel = message.Origin == "deepseek" ? "DeepSeek Agent" : "本地说明";
        TimeText = message.CreatedAt.ToString("HH:mm");
    }

    public bool IsUser { get; }
    public bool IsAssistant { get; }
    public string RoleLabel => IsUser ? "你" : "Mochi";
    public string OriginLabel { get; }
    public string TimeText { get; }

    public string Content
    {
        get => _content;
        set => SetProperty(ref _content, value);
    }
}
