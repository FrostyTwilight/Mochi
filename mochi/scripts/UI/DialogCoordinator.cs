using System;
using System.Linq;
using Mochi.Frontend.Core;

namespace Mochi.UI;

/// <summary>Owns the reusable dialogs and the store operations that follow their answers.</summary>
public sealed class DialogCoordinator
{
    private readonly ConfirmDialog _confirm;
    private readonly TextPromptDialog _prompt;
    private readonly RecordEditorDialog _recordEditor;
    private readonly CategoryManagerDialog _categories;
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;

    private Action? _confirmAction;
    private Action<string>? _promptAction;
    private bool _reopenCategoriesAfterPrompt;
    private string? _editingRecordId;

    public DialogCoordinator(ConfirmDialog confirm, TextPromptDialog prompt,
        RecordEditorDialog recordEditor, CategoryManagerDialog categories,
        WorkbenchStore store, WorkbenchBus bus)
    {
        _confirm = confirm;
        _prompt = prompt;
        _recordEditor = recordEditor;
        _categories = categories;
        _store = store;
        _bus = bus;

        _confirm.Confirmed += OnConfirmAccepted;
        _confirm.Cancelled += () => _confirmAction = null;
        _prompt.Confirmed += OnPromptAccepted;
        _prompt.Cancelled += OnPromptCancelled;
        _recordEditor.SaveRequested += OnRecordSaved;
        _categories.AddRequested += OnAddCategoryRequested;
        _categories.RenameRequested += OnRenameCategoryRequested;
        _categories.DeleteRequested += OnDeleteCategoryRequested;
    }

    public bool HasOpenDialog =>
        _confirm.Visible || _prompt.Visible || _recordEditor.Visible || _categories.Visible;

    public void Confirm(string title, string message, string confirmText, bool danger, Action action)
    {
        _confirmAction = action;
        _confirm.Configure(title, message, confirmText, danger);
    }

    public void Prompt(string title, string initial, string placeholder, string confirmText,
        Action<string> onConfirmed)
    {
        _reopenCategoriesAfterPrompt = false;
        _promptAction = onConfirmed;
        _prompt.Configure(title, "", initial, placeholder, confirmText);
    }

    public void EditRecord(string id)
    {
        var record = _store.Data.Records.FirstOrDefault(r => r.Id == id);
        if (record is null)
        {
            return;
        }

        _editingRecordId = id;
        _recordEditor.Configure(record, _store.Data.Categories);
    }

    public void ConfirmDeleteRecord(string id)
    {
        var record = _store.Data.Records.FirstOrDefault(r => r.Id == id);
        if (record is null)
        {
            return;
        }

        var preview = record.Content.Length > 70 ? record.Content[..70] + "…" : record.Content;
        Confirm("删除这条记录？", $"“{preview}”\n\n删除后无法恢复。", "删除记录", danger: true, () =>
        {
            _store.DeleteRecord(id);
            _bus.Notify("记录已删除");
            _bus.RecordsUpdated();
        });
    }

    public void ManageCategories(string? error = null)
    {
        _categories.Bind(_store.Data.Categories, error);
        _categories.Visible = true;
    }

    public bool CloseTopmost()
    {
        if (_recordEditor.Visible)
        {
            _recordEditor.Visible = false;
            _editingRecordId = null;
            return true;
        }

        if (_prompt.Visible)
        {
            _prompt.Visible = false;
            OnPromptCancelled();
            return true;
        }

        if (_confirm.Visible)
        {
            _confirm.Visible = false;
            _confirmAction = null;
            return true;
        }

        if (_categories.Visible)
        {
            _categories.Visible = false;
            return true;
        }

        return false;
    }

    private void OnConfirmAccepted()
    {
        var action = _confirmAction;
        _confirmAction = null;
        action?.Invoke();
    }

    private void OnRecordSaved(string content, string category)
    {
        if (_editingRecordId is null)
        {
            return;
        }

        _store.UpdateRecord(_editingRecordId, content, category);
        _editingRecordId = null;
        _bus.Notify("记录已更新");
        _bus.RecordsUpdated();
    }

    private void OnPromptAccepted(string text)
    {
        var action = _promptAction;
        _promptAction = null;
        var reopenCategories = _reopenCategoriesAfterPrompt;
        _reopenCategoriesAfterPrompt = false;
        action?.Invoke(text);
        if (reopenCategories)
        {
            _categories.Bind(_store.Data.Categories);
            _categories.Visible = true;
        }
    }

    private void OnPromptCancelled()
    {
        _promptAction = null;
        if (_reopenCategoriesAfterPrompt)
        {
            _reopenCategoriesAfterPrompt = false;
            _categories.Visible = true;
        }
    }

    private void OnAddCategoryRequested(string name)
    {
        name = name.Trim();
        if (_store.Data.Categories.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            _categories.SetError($"分类“{name}”已经存在。");
            return;
        }

        _store.AddCategory(name);
        _categories.ClearField();
        _categories.Bind(_store.Data.Categories);
        _bus.RecordsUpdated();
        _bus.Notify($"已添加分类「{name}」");
    }

    private void OnRenameCategoryRequested(string category)
    {
        _reopenCategoriesAfterPrompt = true;
        _promptAction = text =>
        {
            var newName = text.Trim();
            if (newName == category)
            {
                return;
            }

            if (_store.Data.Categories.Contains(newName, StringComparer.OrdinalIgnoreCase))
            {
                _bus.Notify($"分类“{newName}”已经存在。", error: true);
                return;
            }

            _store.RenameCategory(category, newName);
            _bus.RecordsUpdated();
            _bus.Notify("分类已重命名");
        };
        _prompt.Configure("重命名分类", "", category, "分类名称", "重命名");
    }

    private void OnDeleteCategoryRequested(string category)
    {
        Confirm("删除分类？",
            $"删除“{category}”后，该分类下的记录会移入“{WorkbenchStore.Uncategorized}”，记录本身不会被删除。",
            "删除分类", danger: true, () =>
            {
                _store.DeleteCategory(category);
                _bus.RecordsUpdated();
                _categories.Bind(_store.Data.Categories);
                _categories.Visible = true;
                _bus.Notify("分类已删除，记录已移入未分类");
            });
    }
}
