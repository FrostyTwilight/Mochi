using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Mochi.Frontend.Core;

namespace Mochi.Frontend.Views;

public partial class QuickCaptureWindow : Window
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;
    private bool _allowClose;

    public QuickCaptureWindow(WorkbenchStore store, WorkbenchBus bus)
    {
        _store = store;
        _bus = bus;
        InitializeComponent();
        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                Hide();
            }
        };
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        CaptureEdit.AddHandler(KeyDownEvent, OnCaptureKeyDown, RoutingStrategies.Tunnel);
    }

    public void OpenWindow(Window owner)
    {
        CategoryOption.ItemsSource = _store.Data.Categories.ToList();
        CategoryOption.SelectedIndex = Math.Max(0, _store.Data.Categories.IndexOf("灵感"));
        CaptureEdit.Text = "";
        StatusText.Classes.Remove("error");
        StatusText.Text = "记录保存在本机 · Ctrl+Enter 收下";
        if (!IsVisible)
        {
            Show(owner);
        }

        Activate();
        Dispatcher.UIThread.Post(() => CaptureEdit.Focus());
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        Close();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private void OnCaptureKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            Save();
            e.Handled = true;
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Hide();

    private void OnSaveClick(object? sender, RoutedEventArgs e) => Save();

    private void Save()
    {
        var text = CaptureEdit.Text?.Trim() ?? "";
        if (text.Length == 0)
        {
            StatusText.Classes.Add("error");
            StatusText.Text = "写点什么再收下。";
            return;
        }

        var category = CategoryOption.SelectedItem as string ?? WorkbenchStore.Uncategorized;
        _store.AddRecord(text, category, "速记悬窗");
        CaptureEdit.Text = "";
        StatusText.Classes.Remove("error");
        StatusText.Text = $"已收下 · {DateTimeOffset.Now:HH:mm} · 可以继续记下一条";
        _bus.Notify("速记已收下，可在工作台或记录库中继续整理。");
        _bus.RecordsUpdated();
        Dispatcher.UIThread.Post(() => CaptureEdit.Focus());
    }
}
