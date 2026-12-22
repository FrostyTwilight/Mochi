using System;
using System.Linq;
using Godot;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>The default page: today's records, quick statistics and shortcuts.</summary>
public partial class HomePage : VBoxContainer
{
    private WorkbenchStore _store = null!;
    private WorkbenchBus _bus = null!;
    private DialogCoordinator _dialogs = null!;
    private PackedScene _recordCardScene = null!;
    private PackedScene _emptyStateScene = null!;
    private Label _dateLabel = null!;
    private Label _todayNumber = null!;
    private Label _allNumber = null!;
    private Label _conversationNumber = null!;
    private Label _listTitle = null!;
    private Label _recordCountLabel = null!;
    private VBoxContainer _recordList = null!;

    public void Initialize(WorkbenchStore store, WorkbenchBus bus, DialogCoordinator dialogs)
    {
        _store = store;
        _bus = bus;
        _dialogs = dialogs;
        _recordCardScene = GD.Load<PackedScene>("res://scene/components/record_card.tscn");
        _emptyStateScene = GD.Load<PackedScene>("res://scene/components/empty_state.tscn");
        _dateLabel = GetNode<Label>("Header/HeadingColumn/DateLabel");
        _todayNumber = GetNode<Label>("Stats/TodayStat/Row/Text/TodayNumber");
        _allNumber = GetNode<Label>("Stats/AllStat/Row/Text/AllNumber");
        _conversationNumber = GetNode<Label>("Stats/ConversationStat/Row/Text/ConversationNumber");
        _listTitle = GetNode<Label>("Body/RecordsPanel/RecordsColumn/RecordsHeader/HomeListTitle");
        _recordCountLabel = GetNode<Label>("Body/RecordsPanel/RecordsColumn/RecordsHeader/HomeRecordCount/CountLabel");
        _recordList = GetNode<VBoxContainer>("Body/RecordsPanel/RecordsColumn/HomeRecordScroll/HomeRecordList");
        GetNode<Button>("Header/ImportButton").Pressed += () => _bus.RequestImport();
        GetNode<Button>("Body/RecordsPanel/RecordsColumn/RecordsHeader/AllRecordsButton").Pressed +=
            () => _bus.Navigate(AppView.Records);
        _bus.RecordsChanged += Refresh;
        _bus.ConversationsChanged += Refresh;
        Refresh();
    }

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
        _dateLabel.Text = $"{now:yyyy年M月d日}  ·  {RecordFormatting.Weekday(now.DayOfWeek)}";
        _todayNumber.Text = today.Count.ToString();
        _allNumber.Text = _store.Data.Records.Count.ToString();
        _conversationNumber.Text = _store.Data.Conversations.Count.ToString();
        _listTitle.Text = today.Count > 0 ? "今日记录" : "最近记录";
        _recordCountLabel.Text = listed.Count.ToString();

        Clear(_recordList);
        if (listed.Count == 0)
        {
            var empty = _emptyStateScene.Instantiate<EmptyState>();
            _recordList.AddChild(empty);
            empty.Configure("▤", "还没有记录", "在下方输入框写下第一条想法，或从文本文件导入。");
            return;
        }

        foreach (var record in listed)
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
