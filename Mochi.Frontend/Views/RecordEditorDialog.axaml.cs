using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;

namespace Mochi.Frontend.Views;

public partial class RecordEditorDialog : Window
{
    public RecordEditorDialog(RecordItem record, IReadOnlyList<string> categories)
    {
        InitializeComponent();
        ContentEdit.Text = record.Content;
        CategoryOption.ItemsSource = categories;
        CategoryOption.SelectedIndex = Math.Max(0, categories.ToList().IndexOf(record.Category));
        SourceText.Text = $"来源：{record.Source}  ·  创建于 {record.CreatedAt:yyyy-MM-dd HH:mm}";
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            ContentEdit.Focus();
            ContentEdit.CaretIndex = ContentEdit.Text?.Length ?? 0;
        };
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        var content = ContentEdit.Text?.Trim() ?? "";
        if (content.Length == 0)
        {
            ErrorText.Text = "记录内容不能为空。";
            ErrorText.IsVisible = true;
            return;
        }

        var category = CategoryOption.SelectedItem as string ?? WorkbenchStore.Uncategorized;
        Close(new RecordEditResult(content, category));
    }
}
