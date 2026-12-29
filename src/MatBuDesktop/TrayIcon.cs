using Avalonia.Media.Imaging;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>The icon next to the clock or in the menu bar: how things are, back up, pause, open.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly App _app;
    private readonly Backups _backups;
    private readonly MatTrayMenu _menu;
    private readonly MatTray _tray;
    private readonly Dictionary<string, JobState> _told = [];

    public TrayIcon(App app, Backups backups, AppPaths paths)
    {
        (_app, _backups) = (app, backups);
        foreach (var job in backups.Jobs) _told[job.Id] = job.Status.State;
        _menu = new MatTrayMenu(App.ProductName, App.Version, app.Quit)
        {
            Open = () => app.ShowWindow(),
            Info = () => app.ShowWindow(window => window.Go(MainWindow.Place.About)),
            Settings = () => app.ShowWindow(window => window.Go(MainWindow.Place.Settings)),
            LogFolder = () => Ui.OpenExternal(paths.LogFolder)
        };
        Fill();
        _tray = new MatTray(app, _menu, new Bitmap(Ui.Open(OperatingSystem.IsMacOS() ? "tray-macos.png" : "logo-64.png")));
        _backups.Changed += OnChanged;
    }

    private void OnChanged() => Ui.Post(() =>
    {
        Fill();
        _tray.Refresh();
        foreach (var job in _backups.Jobs) Tell(job.Status);
    });

    private void Fill()
    {
        var status = _backups.Overall;
        var text = StatusText.Of(status);
        _menu.State = status is null ? MatState.NotSetUp
            : MatState.Custom(status is { State: JobState.Ready, LastBackup: { } last } ? F("Gesichert, {0}", "Backed up, {0}", Ui.When(last)) : text.Title, "--mat-" + text.Color, text.Color switch
            {
                "danger" => MatStateMark.Cross,
                "warning" => status.State == JobState.Paused ? MatStateMark.Pause : MatStateMark.Ring,
                "accent" => MatStateMark.Dot,
                _ => MatStateMark.None
            });
        _menu.ClearOwn();
        if (status is null) return;
        if (_backups.Jobs.Any(item => item.Status.IsBusy)) _menu.AddOwn(T("Anhalten", "Pause"), () => _ = _backups.PauseAllAsync());
        else _menu.AddOwn(status.State == JobState.Paused ? T("Weiter", "Go on") : T("Jetzt sichern", "Back up now"), _backups.StartAll);
    }

    /// <summary>Only what the person has to do something about, and only once.</summary>
    private void Tell(JobStatus status)
    {
        if (status.IsBusy || _told.GetValueOrDefault(status.Job.Id, JobState.Ready) == status.State) return;
        _told[status.Job.Id] = status.State;
        if (status.State is not (JobState.Failed or JobState.Damaged or JobState.Disconnected or JobState.Locked or JobState.NoRoom or JobState.Held or JobState.Overdue)) return;
        var text = StatusText.Of(status);
        MatNotification.Show(_backups.Jobs.Count > 1 ? $"{status.Job.Name}: {text.Title}" : text.Title, text.Detail, isWarning: true, () => _app.ShowWindow());
    }

    public void Dispose()
    {
        _backups.Changed -= OnChanged;
        _tray.Dispose();
    }
}
