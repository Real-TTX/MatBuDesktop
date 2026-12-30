using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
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

    public OverviewPage(MainWindow window) : base(window, T("Übersicht", "Overview"), MatBuApp.ComputerName)
    {
        _cards = [.. window.Backups.Jobs.Select(job => new JobCard(window, job))];
        _list = new BackupList(window, 3);
        var body = new StackPanel { Spacing = 20 };
        body.Children.AddRange(_cards);
        body.Children.AddRange([new StackPanel { Spacing = 10, Children = { MatFormFields.Section(T("Letzte Sicherungen", "Last backups"), isFirst: true), _list } }]);
        Frame.AddHeaderButton(Ui.Button("plus", T("Neues Ziel", "New target"), () => window.Go(MainWindow.Place.Target)));
        Frame.Body = MatPage.FormBody(body, 1000);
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
    private readonly MatStatTile _room = new("hard-drive", T("Speicherplatz", "Room")), _next = new("clock", T("Nächste Sicherung", "Next backup"));
    private string _actionFor = "";

    public JobCard(MainWindow window, JobBackup job)
    {
        (_window, _job) = (window, job);
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3, Margin = new Thickness(18, 0), Children = { _title, _detail, _bar } };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Children = { _icon, words, _action } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_action, 2);
        var tiles = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 16, Children = { _room, _next } };
        Grid.SetColumn(_next, 1);
        var saved = job.Job;
        var edit = Ui.Button("edit", T("Bearbeiten", "Edit"), () => window.Go(MainWindow.Place.Job, job.Job)).Themed("MatButton.Ghost");
        var name = Ui.Row(MatLayout.IconTile(Ui.IconOf(saved.Kind), 34, 17, MatTone.Accent), saved.Name, F("{0} nach {1}", "{0} to {1}", string.Join(", ", saved.Folders.Select(folder => Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } last ? last : folder)), saved.IsLocal ? saved.Target : window.Core.Settings.Read().Server), edit);
        name.Margin = default;
        Content = new StackPanel { Spacing = 12, Children = { name, Ui.Card(head, 22), tiles } };
    }

    public void Refresh()
    {
        var status = _job.Status;
        var text = StatusText.Of(status);
        _icon.Icon = text.Icon;
        _icon.Use(MatIcon.ForegroundProperty, text.Key);
        (_title.Text, _detail.Text) = (text.Title, text.Detail);
        _bar.IsVisible = status.IsBusy;
        _bar.IsIndeterminate = status.Percent is null;
        _bar.Value = status.Percent ?? 0;
        SetAction(status);

        _room.Show(status.Place is { } place ? Ui.Size(place.UsedBytes) : "–", status.Job.IsLocal ? status.Place?.FreeBytes is { } free ? F("{0} sind am Ziel noch frei", "{0} are still free at the target", Ui.Size(free)) : ""
            : status.Place is { LimitBytes: > 0 } limited ? F("von {0}, für alle deine Computer", "of {0}, for all your computers", Ui.Size(limited.LimitBytes)) : T("für alle deine Computer", "for all your computers"));
        _next.Show(status.IsBusy ? T("läuft gerade", "running now") : status.Next is not { } next ? "–" : next > DateTimeOffset.UtcNow.AddMinutes(1) ? Ui.When(next) : status.State == JobState.Missing ? T("sobald das Laufwerk da ist", "when the drive is there") : T("gleich", "in a moment"),
            status.State == JobState.Paused ? T("wenn du weitermachst", "when you go on") : JobPage.Every(status.Job.EveryHours));
    }

    private void SetAction(JobStatus status)
    {
        var action = JobAction.Of(_window, _job, status);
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

    /// <summary>Different as soon as there is another backup, or a target comes and goes.</summary>
    internal static string Mark(Backups backups) => string.Join('|', backups.Jobs.Select(item => item.Status).Select(status => $"{status.Job.Id} {status.Job.Name} {status.LastBackup:O} {status.State is JobState.Missing or JobState.Disconnected or JobState.Locked}"));

    /// <summary>Loads when there is a new one since the last time.</summary>
    public void Refresh(CancellationToken cancellationToken)
    {
        var now = Mark(_window.Backups);
        if (_listed == now) return;
        _listed = now;
        _ = LoadAsync(now, cancellationToken);
    }

    /// <summary>What there is of every job, the newest first, and a sentence about each that cannot be read.</summary>
    internal static async Task<(IReadOnlyList<(BackupJob Job, BackupVersion Version)> Found, IReadOnlyList<string> Away)> LoadAllAsync(MainWindow window, CancellationToken cancellationToken)
    {
        var (found, away) = (new List<(BackupJob Job, BackupVersion Version)>(), new List<string>());
        foreach (var job in window.Backups.Jobs.Select(item => item.Job))
        {
            try { found.AddRange((await Task.Run(() => window.Core.PlaceOf(job).ComputersAsync(isOnlyThis: true, cancellationToken), cancellationToken)).SelectMany(item => item.Versions).Select(version => (job, version))); }
            catch (KeyMissingException exception) { away.Add(exception.IsKeyringLocked ? exception.Message : F("Für „{0}“ fehlt der Schlüssel.", "The key of “{0}” is missing.", job.Name)); }
            catch (Exception exception) when (exception is HttpRequestException or MatBuException or NotConnectedException or IOException or UnauthorizedAccessException or RepositoryException or TimeoutException)
            {
                away.Add(F("„{0}“ ist gerade nicht erreichbar.", "“{0}” cannot be reached right now.", job.Name));
            }
        }
        return ([.. found.OrderByDescending(item => item.Version.Date)], [.. away.Distinct()]);
    }

    private async Task LoadAsync(string wanted, CancellationToken cancellationToken)
    {
        try
        {
            var (found, away) = await LoadAllAsync(_window, cancellationToken);
            // A later one is on its way.
            if (_listed != wanted) return;
            _rows.Children.Clear();
            if (found.Count == 0 && away.Count == 0) Say(T("Noch keine Sicherung.", "No backup yet."));
            foreach (var (job, version) in found.Take(_limit)) _rows.Children.Add(Line(version, _window.Backups.Jobs.Count > 1 ? job.Name + ", " : ""));
            foreach (var sentence in away) Say(sentence, isMore: true);
        }
        catch (OperationCanceledException) { }
    }

    private void Say(string text, bool isMore = false)
    {
        if (!isMore) _rows.Children.Clear();
        var line = Ui.Text(text, "MatText.Muted");
        line.Margin = new Thickness(10, 9);
        _rows.Children.Add(line);
    }

    internal static string StateOf(BackupVersion version) => version.IsDamaged ? T("Beschädigt", "Damaged") : version.Warnings switch { 0 => T("Gesichert", "Backed up"), 1 => T("1 Hinweis", "1 note"), _ => F("{0:N0} Hinweise", "{0:N0} notes", version.Warnings) };

    private static Control Line(BackupVersion version, string of)
    {
        var isWhole = version is { Warnings: 0, IsDamaged: false };
        var row = Ui.Row(Ui.Glyph(isWhole ? "check-circle" : "alert", isWhole ? "Mat.Success" : "Mat.Warning"), Ui.When(version.Date),
            of + F("{0}, davon {1} neu", "{0}, {1} of it new", Ui.Size(version.Bytes), Ui.Size(version.StoredBytes)),
            Ui.Text(StateOf(version), "MatText.Muted", wraps: false));
        row.Margin = new Thickness(10, 9);
        return row;
    }
}
