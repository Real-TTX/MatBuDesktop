using Avalonia.Media.Imaging;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>The icon next to the clock or in the menu bar: how things are, back up, pause, open.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly ComputerBackup _backup;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private ComputerState _told;

    public TrayIcon(App app, ComputerBackup backup, AppPaths paths)
    {
        (_app, _backup, _told) = (app, backup, backup.Status.State);
        _menu = new MatTrayMenu(App.ProductName, App.Version, app.Quit)
        {
            Open = () => app.ShowWindow(),
            Info = () => app.ShowWindow(window => window.ShowInfo()),
            Settings = () => app.ShowWindow(window => window.Go(MainWindow.Place.Settings)),
            LogFolder = () => Ui.OpenExternal(paths.LogFolder)
        };
        Fill();
        _tray = new MatTray(app, _menu, new Bitmap(Ui.Open(OperatingSystem.IsMacOS() ? "tray-macos.png" : "logo-64.png")));
        _backup.Changed += OnChanged;
    }

    private void OnChanged() => Ui.Post(() =>
    {
        Fill();
        _tray.Refresh();
        Tell(_backup.Status);
    });

    private void Fill()
    {
        var status = _backup.Status;
        var text = StatusText.Of(status);
        _menu.State = status.State is ComputerState.NotConnected or ComputerState.NoFolders ? MatState.NotSetUp
            : MatState.Custom(status is { State: ComputerState.Ready, LastBackup: { } last } ? F("Gesichert, {0}", "Backed up, {0}", Ui.When(last)) : text.Title, "--mat-" + text.Color, text.Color switch
            {
                "danger" => MatStateMark.Cross,
                "warning" => status.State == ComputerState.Paused ? MatStateMark.Pause : MatStateMark.Ring,
                "accent" => MatStateMark.Dot,
                _ => MatStateMark.None
            });
        _menu.ClearOwn();
        if (status.State is ComputerState.Running or ComputerState.Waiting) _menu.AddOwn(T("Anhalten", "Pause"), () => _ = _backup.PauseAsync());
        else if (status.State is not (ComputerState.NotConnected or ComputerState.NoFolders or ComputerState.Disconnected))
            _menu.AddOwn(status.State == ComputerState.Paused ? T("Weiter", "Go on") : T("Jetzt sichern", "Back up now"), _backup.Start);
    }

    /// <summary>Only what the person has to do something about, and only once.</summary>
    private void Tell(ComputerStatus status)
    {
        if (status.State == _told || status.State is ComputerState.Running or ComputerState.Waiting) return;
        _told = status.State;
        if (status.State is not (ComputerState.Failed or ComputerState.Disconnected or ComputerState.NoRoom or ComputerState.Overdue)) return;
        var text = StatusText.Of(status);
        MatNotification.Show(text.Title, text.Detail, isWarning: true, () => _app.ShowWindow());
    }

    public void Dispose()
    {
        _backup.Changed -= OnChanged;
        _tray.Dispose();
    }
}
