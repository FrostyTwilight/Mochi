using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.ViewModels;

public sealed class HomeViewModel : ObservableObject
{
    private readonly WorkbenchStore _store;
    private readonly DialogCoordinator _dialogs;

    public HomeViewModel(WorkbenchStore store, WorkbenchBus bus, DialogCoordinator dialogs)
    {
        _store = store;
        _dialogs = dialogs;
        ImportCommand = new RelayCommand(bus.RequestImport);
        OpenRecordsCommand = new RelayCommand(() => bus.Navigate(AppView.Records));
        bus.RecordsChanged += Refresh;
        bus.ConversationsChanged += Refresh;
        Refresh();
    }

    public ObservableCollection<RecordViewModel> Records { get; } = [];
    public IRelayCommand ImportCommand { get; }
    public IRelayCommand OpenRecordsCommand { get; }
    public string DateText { get; private set; } = "";
    public string TodayCount { get; private set; } = "0";
    public string AllCount { get; private set; } = "0";
    public string ConversationCount { get; private set; } = "0";
    public string ListTitle { get; private set; } = "";
    public string RecordCount { get; private set; } = "0";
    public bool HasRecords => Records.Count > 0;
    public bool HasNoRecords => !HasRecords;

    public void Refresh()
    {
        var now = DateTimeOffset.Now;
        var today = _store.Data.Records
            .Where(record => record.CreatedAt.Date == now.Date)
            .OrderByDescending(record => record.CreatedAt)
            .ToList();
        var listed = today.Count > 0
            ? today
            : _store.Data.Records.OrderByDescending(record => record.CreatedAt).Take(6).ToList();

        DateText = $"{now:yyyy年M月d日}  ·  {RecordFormatting.Weekday(now.DayOfWeek)}";
        TodayCount = today.Count.ToString();
        AllCount = _store.Data.Records.Count.ToString();
        ConversationCount = _store.Data.Conversations.Count.ToString();
        ListTitle = today.Count > 0 ? "今日记录" : "最近记录";
        RecordCount = listed.Count.ToString();

        Records.Clear();
        foreach (var record in listed)
        {
            Records.Add(new RecordViewModel(record, _dialogs));
        }

        OnPropertyChanged(nameof(DateText));
        OnPropertyChanged(nameof(TodayCount));
        OnPropertyChanged(nameof(AllCount));
        OnPropertyChanged(nameof(ConversationCount));
        OnPropertyChanged(nameof(ListTitle));
        OnPropertyChanged(nameof(RecordCount));
        OnPropertyChanged(nameof(HasRecords));
        OnPropertyChanged(nameof(HasNoRecords));
    }
}
