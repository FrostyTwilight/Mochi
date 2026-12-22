using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.ViewModels;

public sealed class CategoryRowViewModel
{
    public CategoryRowViewModel(string category, Action<string> rename, Action<string> delete)
    {
        Name = category;
        var colors = CategoryPalette.ColorsFor(category);
        Background = colors.Background;
        Foreground = colors.Foreground;
        CanModify = category != WorkbenchStore.Uncategorized;
        RenameCommand = new RelayCommand(() => rename(category));
        DeleteCommand = new RelayCommand(() => delete(category));
    }

    public string Name { get; }
    public IBrush Background { get; }
    public IBrush Foreground { get; }
    public bool CanModify { get; }
    public IRelayCommand RenameCommand { get; }
    public IRelayCommand DeleteCommand { get; }
}
