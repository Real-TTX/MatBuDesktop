using System.Reflection;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>One MatBu per person: the backup, the icon next to the clock and the window, which comes and goes.</summary>
public sealed class App : Application
{
    public const string ProductName = "MatBu", Accent = "#0b7f8a";
    private MatBuApp? _core;
    private ComputerBackup? _backup;
    private TrayIcon? _tray;
    private MainWindow? _window;
    private MatSingleInstance? _instance;
    private bool _isEnding;

    public App() => Name = ProductName;

    public static string Version { get; } = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public override void Initialize()
    {
        MatTheme.Install(this, new MatThemeOptions(Accent) { Icon = Ui.AppIcon });
        MatAppMenu.Install(this, ProductName, about: () => ShowWindow(window => window.ShowInfo()), settings: () => ShowWindow(window => window.Go(MainWindow.Place.Settings)), quit: Quit);
    }

    /// <summary>Before the first text is made.</summary>
    public static void UseLanguage(string setting)
    {
        MatLanguage.Apply(setting.Length > 0 ? setting : null);
        CoreLanguage.IsGerman = MatLanguage.IsGerman;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        var paths = AppPaths.Find();
        var args = desktop.Args ?? [];
        _instance = new MatSingleInstance(ProductName, paths.IsSeparate ? paths.DataFolder : null);
        if (!_instance.TryClaim(args))
        {
            Ui.Post(() => desktop.Shutdown());
            return;
        }
        _instance.SecondStart += (_, second) => { if (!second.Contains(Program.Background)) Ui.Post(() => ShowWindow()); };

        _core = new MatBuApp(paths, Version);
        UseLanguage(_core.Settings.Read().Language);
        _backup = new ComputerBackup(_core);
        _tray = new TrayIcon(this, _backup, paths);
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
            activatable.Activated += (_, activation) => { if (activation.Kind == ActivationKind.Reopen) ShowWindow(); };
        if (!args.Contains(Program.Background) || !_core.IsConnected) ShowWindow();
    }

    internal void ShowWindow(Action<MainWindow>? then = null)
    {
        if (_core is null || _backup is null || _isEnding) return;
        if (_window is null)
        {
            _window = new MainWindow(_core, _backup);
            _window.Closed += (_, _) =>
            {
                _window = null;
                if (OperatingSystem.IsMacOS()) MacDock.Show(false);
            };
        }
        if (OperatingSystem.IsMacOS()) MacDock.Show(true);
        _window.Show();
        _window.BringToFront();
        then?.Invoke(_window);
    }

    /// <summary>A running backup is interrupted and goes on with the next start.</summary>
    internal async void Quit()
    {
        if (_isEnding) return;
        _isEnding = true;
        _window?.Close();
        _tray?.Dispose();
        if (_backup is not null) await _backup.DisposeAsync();
        _core?.Dispose();
        _instance?.Dispose();
        (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }
}
