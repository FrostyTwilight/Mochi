using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using System.Diagnostics;
using Mochi.Frontend.Core;
using Mochi.Frontend.Services;
using Mochi.Frontend.Views;

namespace Mochi.Frontend;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            try
            {
                var store = WorkbenchStore.Open(MochiPaths.WorkbenchFile);
                ThemeManager.Apply(store.Data.Settings);
                var window = new MainWindow(store, new WorkbenchBus());
                desktop.MainWindow = window;
                var exitStarted = false;
                var shutdownCompleted = false;
                desktop.ShutdownRequested += (_, args) =>
                {
                    if (shutdownCompleted)
                    {
                        return;
                    }

                    args.Cancel = true;
                    if (exitStarted)
                    {
                        return;
                    }

                    exitStarted = true;
                    _ = CompleteShutdownAsync();
                };

                async Task CompleteShutdownAsync()
                {
                    try
                    {
                        await window.ViewModel.DisposeAsync();
                    }
                    catch (Exception exception)
                    {
                        Trace.TraceError("Could not release frontend services: " + exception);
                    }
                    finally
                    {
                        shutdownCompleted = true;
                        desktop.Shutdown();
                    }
                }
            }
            catch (Exception exception)
            {
                desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                var errorWindow = CreateStartupErrorWindow(exception.Message, MochiPaths.WorkbenchFile);
                errorWindow.Closed += (_, _) => desktop.Shutdown(1);
                desktop.MainWindow = errorWindow;
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static Window CreateStartupErrorWindow(string message, string dataPath)
    {
        var content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 14
        };
        content.Children.Add(new TextBlock
        {
            Text = "Mochi 无法读取工作台数据",
            FontSize = 20,
            FontWeight = FontWeight.Bold
        });
        content.Children.Add(new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#424242")
        });
        content.Children.Add(new TextBlock
        {
            Text = "数据文件：" + dataPath,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#616161"),
            FontSize = 12
        });
        content.Children.Add(new TextBlock
        {
            Text = "请修复或备份该文件后重新打开 Mochi。",
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#616161")
        });
        var closeButton = new Button
        {
            Content = "退出",
            Classes = { "primary" },
            HorizontalAlignment = HorizontalAlignment.Right
        };
        content.Children.Add(closeButton);

        var window = new Window
        {
            Title = "Mochi · 启动失败",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Content = new Border
            {
                Classes = { "modal" },
                Margin = new Thickness(16),
                Child = content
            }
        };
        closeButton.Click += (_, _) => window.Close();
        return window;
    }
}
