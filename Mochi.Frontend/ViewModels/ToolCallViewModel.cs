using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.ViewModels;

public sealed class ToolCallViewModel : ObservableObject
{
    private static readonly IBrush RunningBackground = Brush.Parse("#FFF4CE");
    private static readonly IBrush RunningForeground = Brush.Parse("#7A4E00");
    private static readonly IBrush CompletedBackground = Brush.Parse("#E6F4EA");
    private static readonly IBrush CompletedForeground = Brush.Parse("#0F7B0F");
    private static readonly IBrush FailedBackground = Brush.Parse("#FDE7E9");
    private static readonly IBrush FailedForeground = Brush.Parse("#C42B1C");
    private static readonly IBrush RunningBackgroundDark = Brush.Parse("#4A3A1F");
    private static readonly IBrush RunningForegroundDark = Brush.Parse("#FFD17C");
    private static readonly IBrush CompletedBackgroundDark = Brush.Parse("#123B1A");
    private static readonly IBrush CompletedForegroundDark = Brush.Parse("#8BD88B");
    private static readonly IBrush FailedBackgroundDark = Brush.Parse("#442421");
    private static readonly IBrush FailedForegroundDark = Brush.Parse("#FF9A93");

    private string _arguments;
    private string _status;
    private string? _result;

    public ToolCallViewModel(ChatToolCall call)
        : this(call.Id, call.Name, call.Arguments, call.Status, call.Result)
    {
    }

    public ToolCallViewModel(string id, string name, string arguments = "",
        string status = "running", string? result = null)
    {
        Id = id;
        Name = name;
        _arguments = arguments;
        _status = status;
        _result = result;
    }

    public string Id { get; }
    public string Name { get; }
    public bool HasResult => !string.IsNullOrWhiteSpace(_result);
    public string ArgumentsDisplay => string.IsNullOrWhiteSpace(_arguments) ? "（无参数）" : _arguments;
    public string ResultDisplay => _result ?? "";

    public string Arguments
    {
        get => _arguments;
        set
        {
            if (SetProperty(ref _arguments, value ?? ""))
            {
                OnPropertyChanged(nameof(ArgumentsDisplay));
            }
        }
    }

    public string? Result
    {
        get => _result;
        set
        {
            if (SetProperty(ref _result, value))
            {
                OnPropertyChanged(nameof(HasResult));
                OnPropertyChanged(nameof(ResultDisplay));
            }
        }
    }

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value ?? "running"))
            {
                OnPropertyChanged(nameof(StatusText));
                OnPropertyChanged(nameof(StatusBackground));
                OnPropertyChanged(nameof(StatusForeground));
            }
        }
    }

    public string StatusText => _status switch
    {
        "running" => "正在运行",
        "completed" => "已完成",
        "denied" => "已拒绝",
        "cancelled" => "已取消",
        _ => _status
    };

    public IBrush StatusBackground => _status switch
    {
        "completed" => Pick(CompletedBackground, CompletedBackgroundDark),
        "denied" or "cancelled" => Pick(FailedBackground, FailedBackgroundDark),
        _ => Pick(RunningBackground, RunningBackgroundDark)
    };

    public IBrush StatusForeground => _status switch
    {
        "completed" => Pick(CompletedForeground, CompletedForegroundDark),
        "denied" or "cancelled" => Pick(FailedForeground, FailedForegroundDark),
        _ => Pick(RunningForeground, RunningForegroundDark)
    };

    public ChatToolCall ToModel() => new()
    {
        Id = Id,
        Name = Name,
        Arguments = Arguments,
        Status = Status,
        Result = Result
    };

    public void RefreshTheme()
    {
        OnPropertyChanged(nameof(StatusBackground));
        OnPropertyChanged(nameof(StatusForeground));
    }

    private static IBrush Pick(IBrush light, IBrush dark) => ThemeManager.IsDark ? dark : light;
}
