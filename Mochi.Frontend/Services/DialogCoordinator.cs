using Avalonia.Controls;
using Mochi.Frontend.Core;
using Mochi.Frontend.Views;

namespace Mochi.Frontend.Services;

public sealed record RecordEditResult(string Content, string Category);

/// <summary>Shows the workbench's modal windows and applies the answers to the local store.</summary>
public sealed class DialogCoordinator
{
    private readonly Window _owner;
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;

    public DialogCoordinator(Window owner, WorkbenchStore store, WorkbenchBus bus)
    {
        _owner = owner;
        _store = store;
        _bus = bus;
    }

    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, bool danger = false)
    {
        var dialog = new ConfirmDialog(title, message, confirmText, danger);
        return await dialog.ShowDialog<bool>(_owner);
    }

    public async Task<string?> PromptAsync(string title, string subtitle, string initial,
        string placeholder, string confirmText, int maxLength = 60)
    {
        var dialog = new TextPromptDialog(title, subtitle, initial, placeholder, confirmText, maxLength);
        return await dialog.ShowDialog<string?>(_owner);
    }

    public async Task EditRecordAsync(string id)
    {
        var record = _store.Data.Records.FirstOrDefault(r => r.Id == id);
        if (record is null)
        {
            return;
        }

        var dialog = new RecordEditorDialog(record, _store.Data.Categories);
        var result = await dialog.ShowDialog<RecordEditResult?>(_owner);
        if (result is null)
        {
            return;
        }

        _store.UpdateRecord(id, result.Content, result.Category);
        _bus.Notify("记录已更新");
        _bus.RecordsUpdated();
    }

    public async Task ConfirmDeleteRecordAsync(string id)
    {
        var record = _store.Data.Records.FirstOrDefault(r => r.Id == id);
        if (record is null)
        {
            return;
        }

        var preview = record.Content.Length > 70 ? record.Content[..70] + "…" : record.Content;
        if (!await ConfirmAsync("删除这条记录？", $"“{preview}”\n\n删除后无法恢复。", "删除记录", danger: true))
        {
            return;
        }

        _store.DeleteRecord(id);
        _bus.Notify("记录已删除");
        _bus.RecordsUpdated();
    }

    public async Task ManageCategoriesAsync()
    {
        var dialog = new CategoryManagerDialog(_store, _bus);
        await dialog.ShowDialog(_owner);
    }

    public async Task<bool> OpenSettingsAsync()
    {
        var dialog = new SettingsDialog(_store);
        return await dialog.ShowDialog<bool>(_owner);
    }
}
