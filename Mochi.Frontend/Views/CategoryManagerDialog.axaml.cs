using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Mochi.Frontend.Core;
using Mochi.Frontend.ViewModels;

namespace Mochi.Frontend.Views;

public partial class CategoryManagerDialog : Window
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;

    public CategoryManagerDialog(WorkbenchStore store, WorkbenchBus bus)
    {
        _store = store;
        _bus = bus;
        InitializeComponent();
        DataContext = this;
        RefreshRows();
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        NewCategoryField.KeyDown += OnFieldKeyDown;
        Opened += (_, _) => NewCategoryField.Focus();
    }

    public ObservableCollection<CategoryRowViewModel> Rows { get; } = [];

    private void RefreshRows()
    {
        Rows.Clear();
        foreach (var category in _store.Data.Categories)
        {
            Rows.Add(new CategoryRowViewModel(category, Rename, Delete));
        }
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }

    private void OnFieldKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SubmitAdd();
            e.Handled = true;
        }
    }

    private void OnAddClick(object? sender, RoutedEventArgs e) => SubmitAdd();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();

    private void SubmitAdd()
    {
        var name = NewCategoryField.Text?.Trim() ?? "";
        if (name.Length == 0)
        {
            ShowError("请输入分类名称。");
            return;
        }

        if (_store.Data.Categories.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            ShowError($"分类“{name}”已经存在。");
            return;
        }

        _store.AddCategory(name);
        NewCategoryField.Text = "";
        ErrorText.IsVisible = false;
        RefreshRows();
        _bus.RecordsUpdated();
        _bus.Notify($"已添加分类「{name}」");
        NewCategoryField.Focus();
    }

    private void Rename(string category) => _ = RenameAsync(category);

    private async Task RenameAsync(string category)
    {
        var dialog = new TextPromptDialog("重命名分类", "", category, "分类名称", "重命名", maxLength: 16);
        var requested = await dialog.ShowDialog<string?>(this);
        if (requested is null)
        {
            return;
        }

        var newName = requested.Trim();
        if (newName == category)
        {
            return;
        }

        if (_store.Data.Categories.Contains(newName, StringComparer.OrdinalIgnoreCase))
        {
            ShowError($"分类“{newName}”已经存在。");
            return;
        }

        _store.RenameCategory(category, newName);
        ErrorText.IsVisible = false;
        RefreshRows();
        _bus.RecordsUpdated();
        _bus.Notify("分类已重命名");
    }

    private void Delete(string category) => _ = DeleteAsync(category);

    private async Task DeleteAsync(string category)
    {
        var dialog = new ConfirmDialog("删除分类？",
            $"删除“{category}”后，该分类下的记录会移入“{WorkbenchStore.Uncategorized}”，记录本身不会被删除。",
            "删除分类", danger: true);
        if (!await dialog.ShowDialog<bool>(this))
        {
            return;
        }

        _store.DeleteCategory(category);
        ErrorText.IsVisible = false;
        RefreshRows();
        _bus.RecordsUpdated();
        _bus.Notify("分类已删除，记录已移入未分类");
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }
}
