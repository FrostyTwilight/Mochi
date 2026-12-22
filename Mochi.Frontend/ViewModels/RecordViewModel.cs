using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.ViewModels;

public sealed class RecordViewModel
{
    private readonly RecordItem _record;

    public RecordViewModel(RecordItem record, DialogCoordinator dialogs)
    {
        _record = record;
        var colors = CategoryPalette.ColorsFor(record.Category);
        CategoryBackground = colors.Background;
        CategoryForeground = colors.Foreground;
        TimeText = RecordFormatting.Time(record.CreatedAt);
        SourceText = "·  " + record.Source;
        EditCommand = new AsyncRelayCommand(() => dialogs.EditRecordAsync(record.Id));
        DeleteCommand = new AsyncRelayCommand(() => dialogs.ConfirmDeleteRecordAsync(record.Id));
    }

    public string Content => _record.Content;
    public string Category => _record.Category;
    public IBrush CategoryBackground { get; }
    public IBrush CategoryForeground { get; }
    public string TimeText { get; }
    public string SourceText { get; }
    public IAsyncRelayCommand EditCommand { get; }
    public IAsyncRelayCommand DeleteCommand { get; }
}
