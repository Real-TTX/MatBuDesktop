using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace MatBuDesktop;

internal static class Program
{
    /// <summary>Started with the computer: only the icon next to the clock, no window.</summary>
    public const string Background = Core.Business.Autostart.Argument;

    [STAThread]
    public static int Main(string[] args)
    {
        // "Restart now" of the setting Language: the new process waits until the old one has ended.
        args = MatDesktop.MatRestart.WaitForPrevious(args);
        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseMatFonts()
        // It lives in the menu bar; the Dock shows it while its window is open (MacDock).
        .With(new MacOSPlatformOptions { ShowInDock = false, DisableDefaultApplicationMenuItems = true })
        .With(new Win32PlatformOptions { OverlayPopups = true })
        .LogToTrace();
}
