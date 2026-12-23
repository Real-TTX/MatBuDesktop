using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatBuDesktop.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Server;
using MatDesktop;

namespace MatBuDesktop.Pages;

internal sealed class OverviewPage : Page
{
    private readonly MatIcon _icon = Ui.Glyph("check", size: 32);
    private readonly TextBlock _title = Ui.Text("", "MatText.SectionTitle"), _detail = Ui.Text("", "MatText.Muted");
    private readonly ProgressBar _bar = new() { IsVisible = false, Margin = new Thickness(0, 10, 0, 0) };
    private readonly ContentControl _action = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StatTile _room = new("hard-drive", T("Speicherplatz", "Room")), _next = new("clock", T("Nächste Sicherung", "Next backup"));
    private readonly BackupList _list;
    private string _actionFor = "";
    private DateTimeOffset? _listed;
    private bool _isListed;

    public OverviewPage(MainWindow window) : base(window, T("Übersicht", "Overview"), Environment.MachineName.Split('.')[0])
    {
        var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 3, Children = { _title, _detail, _bar } };
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 18, Children = { _icon, words, _action } };
        Grid.SetColumn(words, 1);
        Grid.SetColumn(_action, 2);
        var tiles = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), ColumnSpacing = 16, Children = { _room, _next } };
        Grid.SetColumn(_next, 1);
        _list = new BackupList(window, 3);
        Body.Children.AddRange([Ui.Card(head, 22), tiles, Ui.Text(T("Letzte Sicherungen", "Last backups"), "MatText.SectionTitle"), _list]);
    }

    public override void Show(ComputerStatus status)
    {
        var text = StatusText.Of(status);
        _icon.Icon = text.Icon;
        _icon.Use(MatIcon.ForegroundProperty, MatTheme.KeyOf("--mat-" + text.Color));
        (_title.Text, _detail.Text) = (text.Title, text.Detail);
        _bar.IsVisible = status.State is ComputerState.Running or ComputerState.Waiting;
        _bar.IsIndeterminate = status.Percent is null;
        _bar.Value = status.Percent ?? 0;
        SetAction(status.State);

        var settings = Window.Core.Settings.Read();
        _room.Value = status.Server is { } server ? Ui.Size(server.UsedBytes) : "–";
        _room.Detail = status.Server is { LimitBytes: > 0 } limited ? F("von {0}, für alle deine Computer", "of {0}, for all your computers", Ui.Size(limited.LimitBytes)) : T("für alle deine Computer", "for all your computers");
        _next.Value = status.State is ComputerState.Running or ComputerState.Waiting ? T("läuft gerade", "running now") : status.Next is { } next ? next <= DateTimeOffset.UtcNow.AddMinutes(1) ? T("gleich", "in a moment") : Ui.When(next) : "–";
        _next.Detail = status.State == ComputerState.Paused ? T("wenn du weitermachst", "when you go on") : SettingsPage.Every(settings.EveryHours);

        if (_isListed && _listed == status.LastBackup) return;
        (_isListed, _listed) = (true, status.LastBackup);
        _ = _list.LoadAsync(Left);
    }

    private void SetAction(ComputerState state)
    {
        var (icon, text) = state switch
        {
            ComputerState.Running or ComputerState.Waiting => ("pause", T("Anhalten", "Pause")),
            ComputerState.Paused => ("play", T("Weiter", "Go on")),
            ComputerState.NoRoom => ("folder", T("Ordner ändern", "Change folders")),
            _ => ("upload", T("Jetzt sichern", "Back up now"))
        };
        if (_actionFor == text) return;
        _actionFor = text;
        _action.Content = Ui.Button(icon, text, icon switch { "pause" => () => _ = Window.Backup.PauseAsync(), "folder" => () => Window.Go(MainWindow.Place.Folders), _ => Window.Backup.Start }, isPrimary: icon != "pause");
    }
}

/// <summary>The backups of this computer, the newest first.</summary>
internal sealed class BackupList : UserControl
{
    private readonly MainWindow _window;
    private readonly int _limit;
    private readonly StackPanel _rows = new();

    public BackupList(MainWindow window, int limit)
    {
        (_window, _limit) = (window, limit);
        Content = Ui.Card(_rows, 8);
        Say(T("Wird geladen …", "Loading …"));
    }

    public async Task LoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var versions = (await _window.Core.Client().ComputersAsync(cancellationToken)).FirstOrDefault(item => item.IsThis)?.Versions ?? [];
            _rows.Children.Clear();
            if (versions.Count == 0) Say(T("Noch keine Sicherung.", "No backup yet."));
            foreach (var version in versions.OrderByDescending(item => item.Date).Take(_limit)) _rows.Children.Add(Line(version));
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is HttpRequestException or MatBuException or NotConnectedException or IOException) { Say(T("MatBu ist gerade nicht erreichbar.", "MatBu cannot be reached right now.")); }
    }

    private void Say(string text)
    {
        _rows.Children.Clear();
        var line = Ui.Text(text, "MatText.Muted");
        line.Margin = new Thickness(10, 9);
        _rows.Children.Add(line);
    }

    private static Control Line(BackupVersion version)
    {
        var isWhole = version.Warnings == 0;
        var row = Ui.Row(Ui.Glyph(isWhole ? "check-circle" : "alert", isWhole ? "Mat.Success" : "Mat.Warning"), Ui.When(version.Date),
            F("{0}, davon {1} neu", "{0}, {1} of it new", Ui.Size(version.Bytes), Ui.Size(version.StoredBytes)),
            Ui.Text(isWhole ? T("Gesichert", "Backed up") : version.Warnings == 1 ? T("1 Hinweis", "1 note") : F("{0:N0} Hinweise", "{0:N0} notes", version.Warnings), "MatText.Muted", wraps: false));
        row.Margin = new Thickness(10, 9);
        return row;
    }
}

internal sealed class HistoryPage : Page
{
    private readonly BackupList _list;
    private DateTimeOffset? _listed = DateTimeOffset.MinValue;

    public HistoryPage(MainWindow window) : base(window, T("Verlauf", "History"), T("Jede Sicherung dieses Computers, die es noch gibt.", "Every backup of this computer that still exists.")) =>
        Body.Children.Add(_list = new BackupList(window, int.MaxValue));

    public override void Show(ComputerStatus status)
    {
        if (_listed == status.LastBackup) return;
        _listed = status.LastBackup;
        _ = _list.LoadAsync(Left);
    }
}
