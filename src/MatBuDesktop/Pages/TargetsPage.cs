using Avalonia;
using Avalonia.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Dialogs;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>What can be done about a job right now, the same on the overview and in the list of the targets.</summary>
internal sealed record JobAction(string Icon, string Text, Action Do)
{
    public static JobAction Of(MainWindow window, JobBackup job, JobStatus status) => status.State switch
    {
        JobState.Running or JobState.Waiting => new("pause", T("Anhalten", "Pause"), () => _ = job.PauseAsync()),
        JobState.Paused => new("play", T("Weiter", "Go on"), job.Start),
        JobState.Disconnected => new("login", T("Verbinden", "Connect"), () => window.Go(MainWindow.Place.Connect)),
        // Only its token at the server lies in the closed keyring: there is no key to enter.
        JobState.Locked when !status.Job.IsEncrypted => new("upload", T("Jetzt sichern", "Back up now"), job.Start),
        JobState.Locked => new("key", T("Schlüssel eingeben", "Enter the key"), () => window.Go(MainWindow.Place.Key, job.Job)),
        JobState.NoRoom => new("folder", T("Ordner ändern", "Change folders"), () => window.Go(MainWindow.Place.Job, job.Job)),
        JobState.Held => new("check", T("Das stimmt so", "This is right"), job.Release),
        _ => new("upload", T("Jetzt sichern", "Back up now"), job.Start)
    };
}

/// <summary>Where this computer backs up to: folders, shares and the MatBu server.</summary>
internal sealed class TargetsPage : Page
{
    /// <param name="Backup">null for the server this computer is connected to, as long as nothing is backed up there.</param>
    private sealed record Entry(BackupJob Job, JobStatus? Status, JobBackup? Backup, string Address);

    private readonly MatEntryList<Entry> _list;
    private readonly Button _run, _edit, _open, _delete;
    private JobAction? _action;
    private string? _shown;

    public TargetsPage(MainWindow window) : base(window, T("Ziele", "Targets"), T("Wohin dieser Computer sichert.", "Where this computer backs up to."))
    {
        _list = new MatEntryList<Entry>(T("Ziele suchen", "Search targets"), T("Ziele", "Targets"), Load, (entry, search) => MatTable.Has(entry.Job.Name, search) || MatTable.Has(entry.Address, search), entry => entry.Job.Id);
        var kind = _list.Toolbar.AddChoice(T("Art", "Kind"), [T("Alle Arten", "All kinds"), .. Enum.GetValues<TargetKind>().Select(Ui.NameOf)], 190);
        _list.Arrange = entries => kind.SelectedIndex > 0 ? entries.Where(entry => (int)entry.Job.Kind == kind.SelectedIndex - 1) : entries;
        _list.Table
            .AddColumn(T("Ziel", "Target"), "3*", NameCell)
            .AddColumn(T("Ort", "Location"), "3*", entry => MatTable.TextCell(entry.Address, "Mat.TextMuted"))
            .AddColumn(T("Letzte Sicherung", "Last backup"), "130", entry => MatTable.TextCell(entry.Status?.LastBackup is { } last ? Ui.When(last) : "–"))
            .AddColumn(T("Zustand", "State"), "190", StateCell);
        _list.Table.EmptyText = T("Noch kein Ziel. Füge eines hinzu.", "No target yet. Add one.");
        _list.Table.ItemActivated += (_, _) => Edit();
        _list.Table.SelectionChanged += (_, _) => ShowActions();

        _run = Ui.Button("upload", T("Jetzt sichern", "Back up now"), () => _action?.Do(), isPrimary: true);
        _edit = Ui.Button("edit", T("Bearbeiten", "Edit"), Edit);
        _open = Ui.Button("external", T("Öffnen", "Open"), () => { if (_list.Table.SelectedItem is { } entry) Ui.OpenExternal(entry.Address); });
        _delete = Ui.Danger("trash", T("Entfernen", "Remove"), () => _ = DeleteAsync());
        MatActionBar.SetSeparated(_delete, true);
        Frame.SetToolbar(_list.Toolbar);
        Frame.Body = _list.Table;
        Frame.SetFooter(new MatActionBar { Children = { _run, Ui.Button("plus", T("Neues Ziel", "New target"), () => window.Go(MainWindow.Place.Target)), _edit, _open, _delete } }, _list.Pager);
    }

    public void Choose(string id)
    {
        _list.ChosenKey = id;
        _list.Refresh();
        ShowActions();
    }

    public override void Refresh()
    {
        // Many times during a backup: the rows are only made anew when they say something else.
        var now = string.Join('\n', Load().Select(entry => $"{entry.Job.Id}|{entry.Job.Name}|{entry.Address}|{entry.Status?.LastBackup}|{(entry.Status is { } status ? StatusText.Of(status).Title : "")}"));
        if (now == _shown) return;
        _shown = now;
        _list.Refresh();
        ShowActions();
    }

    private IReadOnlyList<Entry> Load()
    {
        var server = Window.Core.Settings.Read().Server;
        List<Entry> entries = [.. Window.Backups.Jobs.Select(item => (Item: item, item.Status)).Select(item => new Entry(item.Status.Job, item.Status, item.Item, item.Status.Job.IsLocal ? item.Status.Job.Target : server))];
        if (Window.Core.IsConnected && Window.Backups.OfServer is null) entries.Add(new Entry(new BackupJob { Id = "server", Name = "MatBu" }, null, null, server));
        return entries;
    }

    private static DockPanel NameCell(Entry entry)
    {
        var tile = MatLayout.IconTile(Ui.IconOf(entry.Job.Kind), 34, 17, MatTone.Accent).Docked(Dock.Left);
        tile.Margin = new Thickness(0, 0, 12, 0);
        return new DockPanel { Children = { tile, MatTable.TwoLineCell(entry.Job.Name, Ui.KindOf(entry.Job)) } };
    }

    private static Control StateCell(Entry entry)
    {
        if (entry.Status is null) return MatTable.TextCell(T("Noch keine Ordner", "No folders yet"), "Mat.TextMuted");
        var text = StatusText.Of(entry.Status);
        return new MatStatePill(text.Title, text.Icon, text.Tone) { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center };
    }

    private void ShowActions()
    {
        var entry = _list.Table.SelectedItem;
        _action = entry is null ? null
            : entry is { Backup: { } backup, Status: { } status } ? JobAction.Of(Window, backup, status)
            : new JobAction("folder", T("Ordner wählen", "Choose folders"), () => Window.Go(MainWindow.Place.Job, new BackupJob()));
        var action = _action ?? new JobAction("upload", T("Jetzt sichern", "Back up now"), () => { });
        _run.Content = new MatIconLabel(action.Icon, action.Text);
        _run.Named(action.Text);
        _run.IsEnabled = entry is not null;
        _edit.IsEnabled = _delete.IsEnabled = entry?.Backup is not null;
        _open.IsEnabled = entry is { Address.Length: > 0 } && entry.Status?.State != JobState.Missing;
    }

    private void Edit()
    {
        if (_list.Table.SelectedItem is { } entry) Window.Go(MainWindow.Place.Job, entry.Backup is null ? new BackupJob() : entry.Job);
    }

    private Task DeleteAsync() => TryAsync(async () =>
    {
        if (_list.Table.SelectedItem is not { Backup: not null } entry || !await ConfirmDialog.AskToRemoveAsync(Window, entry.Job)) return;
        await Window.Backups.RemoveAsync(entry.Job.Id);
        Frame.Message.Show(F("„{0}“ ist entfernt. Die Sicherungen dort bleiben.", "“{0}” is removed. The backups there stay.", entry.Job.Name), MatInfoSeverity.Success);
    });
}
