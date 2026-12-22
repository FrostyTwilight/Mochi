using CommunityToolkit.Mvvm.Input;

namespace Mochi.Frontend.ViewModels;

public sealed class CategoryChipViewModel
{
    public CategoryChipViewModel(string category, string label, bool isActive, Action<string> select)
    {
        Category = category;
        Label = label;
        IsActive = isActive;
        SelectCommand = new RelayCommand(() => select(category));
    }

    public string Category { get; }
    public string Label { get; }
    public bool IsActive { get; }
    public IRelayCommand SelectCommand { get; }
}
