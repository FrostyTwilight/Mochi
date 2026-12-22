using System;

namespace Mochi.UI;

public enum AppView
{
    Home,
    Records,
    Chat
}

/// <summary>Small event hub so pages and the shell can talk without knowing each other.</summary>
public sealed class WorkbenchBus
{
    public event Action<AppView>? NavigationRequested;
    public event Action<string>? OpenConversationRequested;
    public event Action? RecordsChanged;
    public event Action? ConversationsChanged;
    public event Action? WorkChanged;
    public event Action<string, bool>? ToastRequested;
    public event Action? ImportRequested;
    public event Action? NewConversationRequested;
    public event Action? FocusComposerRequested;
    public event Action<string>? QuickAskRequested;

    public void Navigate(AppView view) => NavigationRequested?.Invoke(view);
    public void OpenConversation(string id) => OpenConversationRequested?.Invoke(id);
    public void RecordsUpdated() => RecordsChanged?.Invoke();
    public void ConversationsUpdated() => ConversationsChanged?.Invoke();
    public void WorkUpdated() => WorkChanged?.Invoke();
    public void Notify(string message, bool error = false) => ToastRequested?.Invoke(message, error);
    public void RequestImport() => ImportRequested?.Invoke();
    public void RequestNewConversation() => NewConversationRequested?.Invoke();
    public void RequestComposerFocus() => FocusComposerRequested?.Invoke();
    public void RequestQuickAsk(string prompt) => QuickAskRequested?.Invoke(prompt);
}
