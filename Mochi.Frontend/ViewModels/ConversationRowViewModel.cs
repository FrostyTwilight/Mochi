using CommunityToolkit.Mvvm.Input;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.ViewModels;

public sealed class ConversationRowViewModel
{
    public ConversationRowViewModel(Conversation conversation, WorkbenchBus bus, bool isActive)
    {
        Id = conversation.Id;
        Title = (conversation.IsPinned ? "●  " : "") + conversation.Title;
        IsActive = isActive;
        Tooltip = $"{conversation.Title}\n{conversation.Messages.Count} 条消息 · {conversation.UpdatedAt:MM-dd HH:mm}";
        OpenCommand = new RelayCommand(() => bus.OpenConversation(conversation.Id));
    }

    public string Id { get; }
    public string Title { get; }
    public bool IsActive { get; }
    public string Tooltip { get; }
    public IRelayCommand OpenCommand { get; }
}
