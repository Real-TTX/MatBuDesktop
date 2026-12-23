using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatBuDesktop.Controls;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using MatDesktop;

namespace MatBuDesktop.Pages;

internal sealed class OverviewPage : Page
{
    private readonly List<JobCard> _cards;
    private readonly BackupList _list;

    public OverviewPage(MainWindow window) : base(window, T("Übersicht", "Overview"), Environment.MachineName.Split('.')[0])
    {
        _cards = [.. window.Backups.Jobs.Select(job => new JobCard(window, job))];
        _list = new BackupList(window, 3);
        Body.Children.AddRange(_cards);
        var more = Ui.Button("plus", T("Weitere Sicherung", "Another backup"), () => window.Go(MainWindow.Place.Target));
        more.HorizontalAlignment = HorizontalAlignment.Left;
        Body.Children.AddRange([more, Ui.Text(T("Letzte Sicherungen", "Last backups"), "MatText.SectionTitle"), _list]);
    }

    public override void Refresh()
    {
        foreach (var card in _cards) card.Refresh();
        _list.Refresh(Left);
    }
}

/// <summary>One job: how it is, what can be done about it, the room and the next time.</summary>
internal sealed class JobCard : UserControl
{
    private readonly MainWindow _window;
    private readonly JobBackup _job;
    private readonly MatIcon _icon = Ui.Glyph("check", size: 32);
    private readonly TextBlock _title = Ui.Text("", "MatText.SectionTitle"), _detail = Ui.Text("", "MatText.Muted");
    private readonly ProgressBar _bar = new() { IsVisible = false, Margin = new Thickness(0, 10, 0, 0) };
    private readonly ContentControl _action = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StatTile _room = new("hard-drive", T("Speicherplatz", "Room")), _next = new("clock", T("Nächste Sicherung", "Next backup"));
    private string _actionFor = "";

    public JobCard(MainWindow window, JobBackup job)
    {
        (_window, _job) = (window, job);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3, Children = { _title, _detail, _bar } };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 18, Children = { _icon, words, _action } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_action, 2);
        var tiles = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 16, Children = { _room, _next } };
        Grid.SetColumn(_next, 1);
        var saved = job.Job;
        var edit = Ui.Button("edit", T("Bearbeiten", "Edit"), () => window.Go(MainWindow.Place.Job, job.Job)).Themed("MatButton.Ghost");
        var name = Ui.Row(Ui.Glyph(saved.IsLocal ? "hard-drive" : "server"), saved.Name, F("{0} nach {1}", "{0} to {1}", string.Join(", ", saved.Folders.Select(folder => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } last ? last : folder)), saved.IsLocal ? saved.Target : window.Core.Settings.Read().Server), edit);
        name.Margin = default;
        Content = new StackPanel { Spacing = 12, Children = { name, Ui.Card(head, 22), tiles } };
    }

    public void Refresh()
    {
        var status = _job.Status;
        var text = StatusText.Of(status);
        _icon.Icon = text.Icon;
        _icon.Use(MatIcon.ForegroundProperty, MatTheme.KeyOf("--mat-" + text.Color));
        (_title.Text, _detail.Text) = (text.Title, text.Detail);
        _bar.IsVisible = status.IsBusy;
        _bar.IsIndeterminate = status.Percent is null;
        _bar.Value = status.Percent ?? 0;
        SetAction(status);

        _room.Value = status.Place is { } place ? Ui.Size(place.UsedBytes) : "–";
        _room.Detail = status.Job.IsLocal ? status.Place?.FreeBytes is { } free ? F("{0} sind am Ziel noch frei", "{0} are still free at the target", Ui.Size(free)) : ""
            : status.Place is { LimitBytes: > 0 } limited ? F("von {0}, für alle deine Computer", "of {0}, for all your computers", Ui.Size(limited.LimitBytes)) : T("für alle deine Computer", "for all your computers");
        _next.Value = status.IsBusy ? T("läuft gerade", "running now") : status.Next is not { } next ? "–" : next > DateTimeOffset.UtcNow.AddMinutes(1) ? Ui.When(next) : status.State == JobState.Missing ? T("sobald das Laufwerk da ist", "when the drive is there") : T("gleich", "in a moment");
        _next.Detail = status.State == JobState.Paused ? T("wenn du weitermachst", "when you go on") : JobPage.Every(status.Job.EveryHours);
    }

    private void SetAction(JobStatus status)
    {
        (string Icon, string Text, Action Do) action = status.State switch
        {
            JobState.Running or JobState.Waiting => ("pause", T("Anhalten", "Pause"), () => _ = _job.PauseAsync()),
            JobState.Paused => ("play", T("Weiter", "Go on"), _job.Start),
            JobState.Disconnected => ("login", T("Verbinden", "Connect"), () => _window.Go(MainWindow.Place.Connect)),
            JobState.NoRoom => ("folder", T("Ordner ändern", "Change folders"), () => _window.Go(MainWindow.Place.Job, _job.Job)),
            JobState.Held => ("check", T("Das stimmt so", "This is right"), _job.Release),
            _ => ("upload", T("Jetzt sichern", "Back up now"), _job.Start)
        };
        if (_actionFor == action.Text) return;
        _actionFor = action.Text;
        _action.Content = Ui.Button(action.Icon, action.Text, action.Do, isPrimary: action.Icon != "pause");
    }
}

/// <summary>The backups of this computer, the newest first.</summary>
internal sealed class BackupList : UserControl
{
    private readonly MainWindow _window;
    private readonly int _limit;
    private readonly StackPanel _rows = new();
    private string? _listed;

    public BackupList(MainWindow window, int limit)
    {
        (_window, _limit) = (window, limit);
        Content = Ui.Card(_rows, 8);
        Say(T("Wird geladen …", "Loading …"));
    }

    /// <summary>Loads when there is a new one since the last time.</summary>
    public void Refresh(CancellationToken cancellationToken)
    {
        var now = string.Join('|', _window.Backups.Jobs.Select(item => $"{item.Id} {item.Status.LastBackup:O}"));
        if (_listed == now) return;
        _listed = now;
        _ = LoadAsync(cancellationToken);
    }

    private async Task LoadAsync(CancellationToken cancellationToken)
    {
        var (found, away) = (new List<(BackupJob Job, BackupVersion Version)>(), new List<string>());
        foreach (var job in _window.Backups.Jobs.Select(item => item.Job))
        {
            try { found.AddRange((await Task.Run(() => _window.Core.PlaceOf(job).ComputersAsync(isOnlyThis: true, cancellationToken), cancellationToken)).SelectMany(item => item.Versions).Select(version => (job, version))); }
            catch (OperationCanceledException) { return; }
            catch (Exception exception) when (exception is HttpRequestException or MatBuException or NotConnectedException or IOException or UnauthorizedAccessException or RepositoryException) { away.Add(job.Name); }
        }
        _rows.Children.Clear();
        if (found.Count == 0 && away.Count == 0) Say(T("Noch keine Sicherung.", "No backup yet."));
        foreach (var (job, version) in found.OrderByDescending(item => item.Version.Date).Take(_limit)) _rows.Children.Add(Line(version, _window.Backups.Jobs.Count > 1 ? job.Name + ", " : ""));
        foreach (var name in away) Say(F("„{0}“ ist gerade nicht erreichbar.", "“{0}” cannot be reached right now.", name), isMore: true);
    }

    private void Say(string text, bool isMore = false)
    {
        if (!isMore) _rows.Children.Clear();
        var line = Ui.Text(text, "MatText.Muted");
        line.Margin = new Thickness(10, 9);
        _rows.Children.Add(line);
    }

    private static Control Line(BackupVersion version, string of)
    {
        var isWhole = version is { Warnings: 0, IsDamaged: false };
        var row = Ui.Row(Ui.Glyph(isWhole ? "check-circle" : "alert", isWhole ? "Mat.Success" : "Mat.Warning"), Ui.When(version.Date),
            of + F("{0}, davon {1} neu", "{0}, {1} of it new", Ui.Size(version.Bytes), Ui.Size(version.StoredBytes)),
            Ui.Text(version.IsDamaged ? T("Beschädigt", "Damaged") : isWhole ? T("Gesichert", "Backed up") : version.Warnings == 1 ? T("1 Hinweis", "1 note") : F("{0:N0} Hinweise", "{0:N0} notes", version.Warnings), "MatText.Muted", wraps: false));
        row.Margin = new Thickness(10, 9);
        return row;
    }
}

internal sealed class HistoryPage : Page
{
    private readonly BackupList _list;

    public HistoryPage(MainWindow window) : base(window, T("Verlauf", "History"), T("Jede Sicherung dieses Computers, die es noch gibt.", "Every backup of this computer that still exists.")) =>
        Body.Children.Add(_list = new BackupList(window, int.MaxValue));

    public override void Refresh() => _list.Refresh(Left);
}
