using Avalonia.Controls;
using Avalonia.Layout;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>Every backup of this computer that still exists, the newest first.</summary>
internal sealed class HistoryPage : Page
{
    private sealed record Entry(BackupJob Job, BackupVersion Version);

    private readonly MatEntryList<Entry> _list;
    private readonly Button _restore;
    private IReadOnlyList<Entry> _entries = [];
    private string? _shown;

    public HistoryPage(MainWindow window) : base(window, T("Verlauf", "History"), T("Jede Sicherung dieses Computers, die es noch gibt.", "Every backup of this computer that still exists."))
    {
        _list = new MatEntryList<Entry>(T("Verlauf durchsuchen", "Search the history"), T("Verlauf", "History"), () => _entries, (entry, search) => MatTable.Has(entry.Job.Name, search) || MatTable.Has(Ui.When(entry.Version.Date), search), entry => entry.Job.Id + "/" + entry.Version.Id);
        var state = _list.Toolbar.AddChoice(T("Zustand", "State"), [T("Alle Zustände", "All states"), T("Nur mit Hinweisen", "Only with notes")], 190);
        _list.Arrange = entries => state.SelectedIndex == 1 ? entries.Where(entry => !IsWhole(entry.Version)) : entries;
        _list.Table
            .AddColumn(T("Zeitpunkt", "Time"), "2*", entry => MatTable.TextCell(Ui.When(entry.Version.Date)))
            .AddColumn(T("Ziel", "Target"), "2*", entry => MatTable.TextCell(entry.Job.Name, "Mat.TextMuted"))
            .AddColumn(T("Größe", "Size"), "100", entry => MatTable.NumberCell(Ui.Size(entry.Version.Bytes)), alignRight: true)
            .AddColumn(T("Davon neu", "New of it"), "110", entry => MatTable.NumberCell(Ui.Size(entry.Version.StoredBytes)), alignRight: true)
            .AddColumn(T("Zustand", "State"), "170", entry => new MatStatePill(BackupList.StateOf(entry.Version), IsWhole(entry.Version) ? "check-circle" : "alert", entry.Version.IsDamaged ? MatTone.Danger : IsWhole(entry.Version) ? MatTone.Success : MatTone.Warning)
                { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center });
        _list.Table.EmptyText = T("Wird geladen …", "Loading …");
        _restore = Ui.Button("restore", T("Wiederherstellen", "Restore"), Restore, isPrimary: true);
        _restore.IsEnabled = false;
        _list.Table.SelectionChanged += (_, _) => _restore.IsEnabled = _list.Table.SelectedItem is not null;
        _list.Table.ItemActivated += (_, _) => Restore();
        Frame.SetToolbar(_list.Toolbar);
        Frame.Body = _list.Table;
        Frame.SetFooter(new MatActionBar { Children = { _restore } }, _list.Pager);
    }

    private static bool IsWhole(BackupVersion version) => version is { Warnings: 0, IsDamaged: false };

    private void Restore()
    {
        if (_list.Table.SelectedItem is not { } entry) return;
        Window.Go(MainWindow.Place.Restore);
        (Window.Current as RestorePage)?.Prefer(entry.Job.Id, entry.Version.Id);
    }

    public override void Refresh()
    {
        var now = BackupList.Mark(Window.Backups);
        if (now == _shown) return;
        _shown = now;
        _ = TryAsync(async () =>
        {
            var (found, away) = await BackupList.LoadAllAsync(Window, Left);
            if (_shown != now) return;
            _entries = [.. found.Select(item => new Entry(item.Job, item.Version))];
            _list.Table.EmptyText = T("Noch keine Sicherung.", "No backup yet.");
            _list.Refresh();
            _restore.IsEnabled = _list.Table.SelectedItem is not null;
            if (away.Count > 0) Frame.Message.Show(string.Join('\n', away.Select(BackupList.AwayText)), MatInfoSeverity.Warning);
        });
    }
}
