using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia;

[assembly: SupportedOSPlatform("windows")]

namespace Mochi.Frontend;

internal static class Program
{
    private const string WindowTitle = "Mochi · 思考工作台";
    private const string InstanceMutexName = @"Local\Mochi.Frontend.SingleInstance";

    [STAThread]
    public static int Main(string[] args)
    {
        using var instanceMutex = new Mutex(initiallyOwned: true, InstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            BringExistingWindowToFront();
            return 0;
        }

        try
        {
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            instanceMutex.ReleaseMutex();
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    private static void BringExistingWindowToFront()
    {
        var existing = FindWindow(null, WindowTitle);
        if (existing == IntPtr.Zero)
        {
            return;
        }

        ShowWindowAsync(existing, 9);
        SetForegroundWindow(existing);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindow(string? className, string windowName);

    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr handle, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr handle);
}
