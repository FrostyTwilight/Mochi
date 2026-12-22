using System;
using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>Search, filtering and record management.</summary>
public partial class RecordsPage : VBoxContainer
{
    private WorkbenchStore _store = null!;
    private WorkbenchBus _bus = null!;
    private DialogCoordinator _dialogs = null!;
    private PackedScene _recordCardScene = null!;
    private PackedScene _categoryChipScene = null!;
    private PackedScene _emptyStateScene = null!;
    private string _recordQuery = "";
    private string _recordCategory = "";
    private LineEdit _searchField = null!;
    private HFlowContainer _categoryChips = null!;
    private Label _resultLabel = null!;
    private VBoxContainer _recordList = null!;

    public string ActiveCategory => _recordCategory;

    public void Initialize(WorkbenchStore store, WorkbenchBus bus, DialogCoordinator dialogs)
    {
        _store = store;
        _bus = bus;
        _dialogs = dialogs;
        _recordCardScene = GD.Load<PackedScene>("res://scene/components/record_card.tscn");
        _categoryChipScene = GD.Load<PackedScene>("res://scene/components/category_chip.tscn");
        _emptyStateScene = GD.Load<PackedScene>("res://scene/components/empty_state.tscn");
        GetNode<Button>("Header/ImportButton").Pressed += () => _bus.RequestImport();
        GetNode<Button>("Header/AddRecordButton").Pressed += () => _bus.RequestComposerFocus();
        GetNode<Button>("FilterRow/ManageCategoriesButton").Pressed += () => _dialogs.ManageCategories();
        _searchField = GetNode<LineEdit>("RecordSearch");
        _categoryChips = GetNode<HFlowContainer>("FilterRow/CategoryChips");
        _resultLabel = GetNode<Label>("ResultRow/RecordResultLabel");
        _recordList = GetNode<VBoxContainer>("RecordScroll/RecordList");
        _searchField.TextChanged += text =>
        {
            _recordQuery = text;
            RefreshList();
        };
        _bus.RecordsChanged += Refresh;
        Refresh();
    }

    public void Refresh()
    {
        RefreshCategoryChips();
        RefreshList();
    }

    private void RefreshCategoryChips()
    {
        if (_recordCategory.Length > 0 && !_store.Data.Categories.Contains(_recordCategory))
        {
            _recordCategory = "";
        }

        Clear(_categoryChips);
        AddCategoryChip("", "全部", _recordCategory.Length == 0);
        foreach (var category in _store.Data.Categories)
        {
            AddCategoryChip(category, category, _recordCategory == category);
        }
    }

    private void AddCategoryChip(string category, string label, bool active)
    {
        var chip = _categoryChipScene.Instantiate<CategoryChip>();
        _categoryChips.AddChild(chip);
        chip.Bind(category, label, active);
        chip.Selected += value => Callable.From(() => ApplyCategoryFilter(value)).CallDeferred();
    }

    private void ApplyCategoryFilter(string category)
    {
        _recordCategory = category;
        RefreshCategoryChips();
        RefreshList();
    }

    private void RefreshList()
    {
        Clear(_recordList);
        var records = _store.SearchRecords(_recordQuery, _recordCategory);
        _resultLabel.Text = records.Count == 0 ? "没有匹配的记录" : $"共 {records.Count} 条记录";
        if (records.Count == 0)
        {
            var empty = _emptyStateScene.Instantiate<EmptyState>();
            _recordList.AddChild(empty);
            empty.Configure("▤", "没有匹配的记录",
                _store.Data.Records.Count == 0
                    ? "在下方输入框写下第一条想法，或从文本文件导入。"
                    : "换一个关键词或分类试试，已有的记录仍然会显示在这里。");
            return;
        }

        foreach (var record in records)
        {
            var card = _recordCardScene.Instantiate<RecordCard>();
            _recordList.AddChild(card);
            card.Bind(record, RecordFormatting.Time(record.CreatedAt));
            card.EditRequested += _dialogs.EditRecord;
            card.DeleteRequested += _dialogs.ConfirmDeleteRecord;
        }
    }

    private static void Clear(Node container)
    {
        foreach (var child in container.GetChildren())
        {
            container.RemoveChild(child);
            child.QueueFree();
        }
    }
}
