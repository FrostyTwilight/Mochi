using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;
using Mochi.Frontend.ViewModels;

namespace Mochi.Frontend.Views;

public partial class MainWindow : Window
{
    private readonly WorkbenchStore _store;
    private readonly WorkbenchBus _bus;
    private readonly MainViewModel _viewModel;
    private readonly DispatcherTimer _sidebarSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private QuickCaptureWindow? _quickCapture;

    private ColumnDefinition SidebarColumn => ShellGrid.ColumnDefinitions[0];

    public MainWindow(WorkbenchStore store, WorkbenchBus bus)
    {
        _store = store;
        _bus = bus;
        InitializeComponent();
        var dialogs = new DialogCoordinator(this, store, bus);
        _viewModel = new MainViewModel(store, bus, dialogs);
        DataContext = _viewModel;

        _viewModel.ImportRequested += OnImportRequested;
        _viewModel.FocusComposerRequested += FocusComposer;
        _viewModel.QuickCaptureRequested += ShowQuickCapture;
        _viewModel.Composer.FocusRequested += FocusComposer;
        ComposerInput.AddHandler(KeyDownEvent, OnComposerKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        SidebarColumn.Width = new GridLength(NormalizeSidebarWidth(store.Data.Settings.SidebarWidth));
        SidebarColumn.PropertyChanged += OnSidebarColumnPropertyChanged;
        _sidebarSaveTimer.Tick += (_, _) => SaveSidebarWidth();
        Closed += (_, _) =>
        {
            _sidebarSaveTimer.Stop();
            SaveSidebarWidth();
            _quickCapture?.CloseForShutdown();
        };
    }

    public MainViewModel ViewModel => _viewModel;

    public double SidebarWidth
    {
        get => SidebarColumn.Width.Value;
        set => SidebarColumn.Width = new GridLength(NormalizeSidebarWidth(value));
    }

    private static double NormalizeSidebarWidth(double width) =>
        double.IsFinite(width)
            ? Math.Clamp(width, WorkbenchSettings.MinSidebarWidth, WorkbenchSettings.MaxSidebarWidth)
            : WorkbenchSettings.DefaultSidebarWidth;

    private void OnSidebarColumnPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property != ColumnDefinition.WidthProperty)
        {
            return;
        }

        _sidebarSaveTimer.Stop();
        _sidebarSaveTimer.Start();
    }

    private void SaveSidebarWidth()
    {
        _sidebarSaveTimer.Stop();
        if (SidebarColumn.Width.IsAbsolute)
        {
            var width = NormalizeSidebarWidth(SidebarColumn.Width.Value);
            if (Math.Abs(_store.Data.Settings.SidebarWidth - width) >= 0.05)
            {
                _store.SetSidebarWidth(width);
            }
        }
    }

    private void FocusComposer() =>
        Dispatcher.UIThread.Post(() => ComposerInput.Focus(), DispatcherPriority.Input);

    private void ShowQuickCapture()
    {
        _quickCapture ??= new QuickCaptureWindow(_store, _bus);
        _quickCapture.OpenWindow(this);
    }

    private async void OnImportRequested()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "导入文本到记录库",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("文本文件")
                {
                    Patterns = ["*.txt", "*.md", "*.json", "*.csv"]
                }
            ]
        });
        if (files.Count == 0)
        {
            return;
        }

        var path = files[0].TryGetLocalPath();
        if (path is null)
        {
            _bus.Notify("只能导入本机文件。", error: true);
            return;
        }

        try
        {
            _viewModel.ImportTextFile(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _bus.Notify("导入失败：" + exception.Message, error: true);
        }
    }

    private void OnComposerKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        var withCtrl = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        var withShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var sendWithCtrl = _store.Data.Settings.SendWithCtrlEnter;
        if (!(sendWithCtrl ? withCtrl : !withCtrl && !withShift))
        {
            return;
        }

        e.Handled = true;
        Dispatcher.UIThread.Post(() => _viewModel.Composer.SubmitNow(), DispatcherPriority.Input);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Space &&
            e.KeyModifiers.HasFlag(KeyModifiers.Shift) &&
            (e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta)))
        {
            e.Handled = true;
            ShowQuickCapture();
        }
    }
}
