using CommunityToolkit.Mvvm.ComponentModel;

namespace Mochi.Frontend.ViewModels;

public sealed class ToolOptionViewModel : ObservableObject
{
    private readonly Action<ToolOptionViewModel, bool> _onSelectionChanged;
    private bool _isSelected;
    private bool _isEnabled;

    public ToolOptionViewModel(string name, string title, string description,
        Action<ToolOptionViewModel, bool> onSelectionChanged)
    {
        Name = name;
        Title = title;
        Description = description;
        _onSelectionChanged = onSelectionChanged;
    }

    public string Name { get; }
    public string Title { get; }
    public string Description { get; }
    public string AccessibleName => $"{Name} · {Title}";

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _onSelectionChanged(this, value);
            }
        }
    }

    public bool IsEnabled
    {
        get => _isEnabled;
        set => SetProperty(ref _isEnabled, value);
    }
}
