using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.ViewModels;

public sealed class RecordsViewModel : ObservableObject
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;
    private readonly DialogCoordinator _dialogs;
    private string _query = "";
    private string _selectedCategory = "";
    private string _resultText = "";
    private string _emptyTitle = "";
    private string _emptyDetail = "";

    public RecordsViewModel(WorkbenchStore store, WorkbenchBus bus, DialogCoordinator dialogs)
    {
        _store = store;
        _bus = bus;
        _dialogs = dialogs;
        ImportCommand = new RelayCommand(_bus.RequestImport);
        AddRecordCommand = new RelayCommand(_bus.RequestComposerFocus);
        ManageCategoriesCommand = new AsyncRelayCommand(_dialogs.ManageCategoriesAsync);
        _bus.RecordsChanged += Refresh;
        Refresh();
    }

    public ObservableCollection<CategoryChipViewModel> CategoryChips { get; } = [];
    public ObservableCollection<RecordViewModel> Records { get; } = [];
    public IRelayCommand ImportCommand { get; }
    public IRelayCommand AddRecordCommand { get; }
    public IAsyncRelayCommand ManageCategoriesCommand { get; }
    public string ActiveCategory => _selectedCategory;
    public string ResultText { get => _resultText; private set => SetProperty(ref _resultText, value); }
    public string EmptyTitle { get => _emptyTitle; private set => SetProperty(ref _emptyTitle, value); }
    public string EmptyDetail { get => _emptyDetail; private set => SetProperty(ref _emptyDetail, value); }
    public bool HasNoRecords => Records.Count == 0;

    public string SearchQuery
    {
        get => _query;
        set
        {
            value ??= "";
            if (SetProperty(ref _query, value))
            {
                RefreshList();
            }
        }
    }

    public void Refresh()
    {
        RefreshCategoryChips();
        RefreshList();
    }

    private void RefreshCategoryChips()
    {
        if (_selectedCategory.Length > 0 && !_store.Data.Categories.Contains(_selectedCategory))
        {
            _selectedCategory = "";
        }

        CategoryChips.Clear();
        CategoryChips.Add(new CategoryChipViewModel("", "全部", _selectedCategory.Length == 0, ApplyCategoryFilter));
        foreach (var category in _store.Data.Categories)
        {
            CategoryChips.Add(new CategoryChipViewModel(category, category, _selectedCategory == category, ApplyCategoryFilter));
        }
    }

    private void ApplyCategoryFilter(string category)
    {
        _selectedCategory = category;
        RefreshCategoryChips();
        RefreshList();
    }

    private void RefreshList()
    {
        var records = _store.SearchRecords(_query, _selectedCategory);
        ResultText = records.Count == 0 ? "没有匹配的记录" : $"共 {records.Count} 条记录";
        EmptyTitle = "没有匹配的记录";
        EmptyDetail = _store.Data.Records.Count == 0
            ? "在下方输入框写下第一条想法，或从文本文件导入。"
            : "换一个关键词或分类试试，已有的记录仍然会显示在这里。";

        Records.Clear();
        foreach (var record in records)
        {
            Records.Add(new RecordViewModel(record, _dialogs));
        }

        OnPropertyChanged(nameof(HasNoRecords));
    }
}
