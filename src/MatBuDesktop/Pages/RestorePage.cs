using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatBu.Services.Repository;
using MatBuDesktop.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>Choose a computer and a day, walk through the folders, tick what is wanted and take it into a folder. The originals are never touched.</summary>
internal sealed class RestorePage : Page
{
    private RestoreService? _service;
    private readonly ComboBox _source = new() { MinWidth = 200 };
    private readonly ComboBox _computer = new() { MinWidth = 200 }, _version = new() { MinWidth = 240 };
    private readonly WrapPanel _way = new() { ItemSpacing = 2 };
    private readonly StackPanel _rows = new();
    private readonly HashSet<string> _chosen = [];
    private readonly Button _restore, _cancel, _open;
    private readonly TextBlock _count = Ui.Text("", "MatText.Muted");
    private readonly ProgressBar _bar = new() { IsVisible = false };
    private CancellationTokenSource? _listing, _run;
    private string _folder = "", _restoredTo = "";
    private string? _wanted, _unlocked;
    /// <summary>While the chosen computer is encrypted and its key is missing.</summary>
    internal KeyEntry? KeyEntry { get; private set; }

    /// <param name="from">A folder with backups that belongs to no job of this computer.</param>
    public RestorePage(MainWindow window, BackupJob? from = null) : base(window, T("Wiederherstellen", "Restore"), T("Wähle Dateien oder Ordner und lege sie in einen Ordner deiner Wahl.", "Choose files or folders and put them into a folder of your choice."))
    {
        _restore = Ui.Button("restore", T("In einen Ordner …", "Into a folder …"), () => _ = PickFolderAsync(T("Wohin wiederherstellen?", "Restore into which folder?"), folder => _ = RestoreAsync(folder)), isPrimary: true);
        _cancel = Ui.Button("x", T("Abbrechen", "Cancel"), () => _run?.Cancel());
        _cancel.IsVisible = false;
        _open = Ui.Button("folder-open", T("Ordner öffnen", "Open the folder"), () => Ui.OpenExternal(_restoredTo));
        _open.IsVisible = false;
        _count.VerticalAlignment = VerticalAlignment.Center;
        _computer.SelectionChanged += (_, _) => ShowVersions();
        _version.SelectionChanged += (_, _) =>
        {
            _chosen.Clear();
            Count();
            Go("");
        };
        List<BackupJob> sources = [.. window.Backups.Jobs.Select(item => item.Job)];
        if (window.Core.IsConnected && window.Backups.OfServer is null) sources.Add(new BackupJob { Name = "MatBu" });
        if (from is not null) sources.Insert(0, from);
        if (sources.Count == 0)
        {
            // Nothing set up here yet: the backup of an earlier computer can still be read.
            Frame.Body = new MatEmptyState("restore", T("Es gibt noch keine Sicherung.", "There is no backup yet."), T("Öffne die Sicherung eines anderen Computers, um Dateien zurückzuholen.", "Open the backup of another computer to get files back."),
                Ui.Button("folder-open", T("Vorhandene Sicherung öffnen", "Open an existing backup"), () => _ = OpenBackupAsync(), isPrimary: true));
            return;
        }
        _source.Named(T("Ziel", "Target"));
        _computer.Named("Computer");
        _version.Named(T("Zeitpunkt", "Time"));
        Frame.SetToolbar(new WrapPanel { ItemSpacing = 10, LineSpacing = 8, Children = { _source, _computer, _version } });
        _way.Margin = new Thickness(0, 0, 0, 8);
        _bar.Margin = new Thickness(0, 12, 0, 0);
        var list = Ui.Card(new ScrollViewer { Content = _rows, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, 6);
        Frame.Body = new DockPanel { Children = { _way.Docked(Dock.Top), _bar.Docked(Dock.Bottom), list } };
        Frame.SetFooter(new MatActionBar { Children = { _restore, _cancel, _open, Ui.Button("external", T("Andere Sicherung öffnen", "Open another backup"), () => _ = OpenBackupAsync()) } }, _count);
        Count();
        _source.ItemsSource = sources.Select(item => new Choice(item.Name, item)).ToList();
        _source.IsVisible = sources.Count > 1;
        _source.SelectionChanged += (_, _) => _ = TryAsync(LoadAsync);
        _source.SelectedIndex = 0;
    }

    /// <summary>Shows this version as soon as the list of them is there.</summary>
    public void Prefer(string job, string version)
    {
        _wanted = version;
        if (_source.ItemsSource?.Cast<Choice>().FirstOrDefault(item => item.Value is BackupJob found && found.Id == job) is { } source) _source.SelectedItem = source;
    }

    private sealed record Choice(string Text, object Value)
    {
        public override string ToString() => Text;
    }

    private string Version => (_version.SelectedItem as Choice)?.Value is BackupVersion version ? version.Id : "";

    private async Task LoadAsync()
    {
        if ((_source.SelectedItem as Choice)?.Value is not BackupJob source) return;
        _service = new RestoreService(Window.Core, source);
        (_computer.ItemsSource, _version.ItemsSource) = (null, null);
        _way.Children.Clear();
        Say(T("Wird geladen …", "Loading …"));
        IReadOnlyList<Computer> all;
        try { all = await Task.Run(() => Window.Core.PlaceOf(source).ComputersAsync(isOnlyThis: false, Left), Left); }
        catch
        {
            Say("");
            throw;
        }
        // Somebody was faster and has chosen another one.
        if (!ReferenceEquals((_source.SelectedItem as Choice)?.Value, source)) return;
        var computers = all.Where(item => item.Versions.Count > 0 || item.IsLocked).OrderByDescending(item => item.IsThis).ThenBy(item => item.IsLocked).ToList();
        _computer.ItemsSource = computers.Select(item => new Choice(item.Name + (item.IsLocked ? T(" (verschlüsselt)", " (encrypted)") : item.IsThis ? T(" (dieser)", " (this one)") : ""), item)).ToList();
        _computer.SelectedIndex = computers.Count > 0 ? Math.Max(0, computers.FindIndex(item => _unlocked is not null && item.Id.Split('/')[0] == _unlocked)) : -1;
        _unlocked = null;
        if (computers.Count == 0) Say(T("Es gibt noch keine Sicherung.", "There is no backup yet."));
    }

    private void ShowVersions()
    {
        KeyEntry = null;
        if ((_computer.SelectedItem as Choice)?.Value is not Computer computer) return;
        _version.IsVisible = !computer.IsLocked;
        var versions = computer.Versions.OrderByDescending(item => item.Date).ToList();
        _version.ItemsSource = versions.Select(item => new Choice(Ui.When(item.Date), item)).ToList();
        _version.SelectedIndex = Math.Max(0, versions.FindIndex(item => item.Id == _wanted));
        _wanted = null;
        if (computer.IsLocked) AskForKey(computer);
    }

    private void AskForKey(Computer computer)
    {
        _listing?.Cancel();
        _way.Children.Clear();
        _rows.Children.Clear();
        KeyEntry = new KeyEntry(() => _ = UnlockAsync(computer));
        _rows.Children.Add(new StackPanel
        {
            Spacing = 14, Margin = new Thickness(14, 12),
            Children = { Ui.Text(F("Die Sicherungen von „{0}“ sind verschlüsselt.", "The backups of “{0}” are encrypted.", computer.Name)), KeyEntry, new MatActionBar { Children = { Ui.Button("key", T("Entsperren", "Unlock"), () => _ = UnlockAsync(computer), isPrimary: true) } } }
        });
    }

    internal Task UnlockAsync(Computer computer) => TryAsync(async () =>
    {
        if (KeyEntry is not { } entry || (_source.SelectedItem as Choice)?.Value is not BackupJob source) return;
        if (!await entry.UseAsync(text => Task.Run(() => new FolderPlace(Window.Core, source).UnlockAsync(text, isOnlyThis: false, Left), Left))) return;
        _unlocked = computer.Id;
        // A job that has waited for this key goes on.
        _ = Window.Backups.RefreshAsync(default);
        await LoadAsync();
    });

    /// <summary>For tests: with the computer that is chosen.</summary>
    internal Task UnlockAsync() => (_computer.SelectedItem as Choice)?.Value is Computer computer ? UnlockAsync(computer) : Task.CompletedTask;

    private void Go(string folder) => _ = TryAsync(async () =>
    {
        if (Version.Length == 0 || _service is null) return;
        _listing?.Cancel();
        var listing = _listing = CancellationTokenSource.CreateLinkedTokenSource(Left);
        ShowWay(folder);
        Say(T("Wird geladen …", "Loading …"));
        try
        {
            var items = await _service.ListAsync(Version, folder, listing.Token);
            // Down to where there is something to choose: nobody wants to click through C, Users and Anna.
            while (folder.Length == 0 || _folder.Length == 0)
            {
                if (items is not [{ IsFolder: true } only]) break;
                (folder, items) = (only.Path, await _service.ListAsync(Version, only.Path, listing.Token));
            }
            _folder = folder;
            ShowWay(folder);
            _rows.Children.Clear();
            if (items.Count == 0) Say(T("Dieser Ordner ist leer.", "This folder is empty."));
            foreach (var item in items.Take(2000)) _rows.Children.Add(Line(item));
            if (items.Count > 2000) _rows.Children.Add(Ui.Text(F("und {0:N0} weitere, wähle dafür den ganzen Ordner", "and {0:N0} more, choose the whole folder for them", items.Count - 2000), "MatText.Muted"));
        }
        catch when (!listing.IsCancellationRequested)
        {
            Say("");
            throw;
        }
    });

    private void ShowWay(string folder)
    {
        _way.Children.Clear();
        Step(T("Alles", "Everything"), "");
        var path = "";
        foreach (var part in folder.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path = path.Length == 0 ? part : path + "/" + part;
            _way.Children.Add(Ui.Glyph("chevron-right", "Mat.TextFaint", 14));
            Step(part, path);
        }

        void Step(string text, string target)
        {
            var step = new Button { Content = text, IsEnabled = target != folder }.Themed("MatButton.Link");
            step.Margin = new Thickness(2, 0);
            step.Click += (_, _) => Go(target);
            _way.Children.Add(step);
        }
    }

    private Control Line(BackupItem item)
    {
        var box = new CheckBox { IsChecked = _chosen.Contains(item.Path), VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(box, item.Name);
        box.IsCheckedChanged += (_, _) =>
        {
            if (box.IsChecked == true) _chosen.Add(item.Path); else _chosen.Remove(item.Path);
            Count();
        };
        var lead = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { box, Ui.Glyph(item.IsFolder ? "folder" : "file", item.IsFolder ? "Mat.Accent" : "Mat.TextMuted") } };
        var changed = item.IsFolder ? "" : T("geändert ", "changed ") + Ui.When(new DateTimeOffset(item.Modified, TimeSpan.Zero));
        Control end = item.IsFolder ? Ui.Button("chevron-right", T("Öffnen", "Open"), () => Go(item.Path)) : Ui.Text(Ui.Size(item.Size), "MatText.Muted", wraps: false);
        if (end is Button open) open.Themed("MatButton.Ghost");
        var row = Ui.Row(lead, item.Name, changed, end);
        row.Margin = new Thickness(10, 5);
        row.DoubleTapped += (_, _) => { if (item.IsFolder) Go(item.Path); };
        return row;
    }

    private void Say(string text)
    {
        _rows.Children.Clear();
        var line = Ui.Text(text, "MatText.Muted");
        line.Margin = new Thickness(10, 9);
        _rows.Children.Add(line);
    }

    private void Count()
    {
        _restore.IsEnabled = _chosen.Count > 0 && _run is null;
        _count.Text = _chosen.Count == 0 ? T("Noch nichts ausgewählt", "Nothing chosen yet") : F("{0} ausgewählt", "{0} chosen", _chosen.Count);
    }

    internal void Choose(string path)
    {
        _chosen.Add(path);
        Count();
    }

    /// <summary>Into a new folder inside of the chosen one, so nothing that is there is replaced.</summary>
    internal Task RestoreAsync(string folder) => TryAsync(async () =>
    {
        _open.IsVisible = false;
        using var run = _run = CancellationTokenSource.CreateLinkedTokenSource(Left);
        (_bar.IsVisible, _bar.IsIndeterminate, _cancel.IsVisible) = (true, true, true);
        Count();
        try
        {
            var target = Path.Combine(folder, "MatBu " + DateTime.Now.ToString("yyyy-MM-dd HH-mm-ss", Culture));
            var progress = new Progress<RestoreProgress>(item =>
            {
                if (_run != run) return;
                (_bar.IsIndeterminate, _bar.Value) = (item.TotalBytes == 0, item.TotalBytes == 0 ? 0 : item.Bytes * 100d / item.TotalBytes);
                _count.Text = F("{0} von {1}", "{0} of {1}", Ui.Size(item.Bytes), Ui.Size(item.TotalBytes));
            });
            var report = await Task.Run(() => _service!.RunAsync(Version, [.. _chosen], target, progress, run.Token));
            _chosen.Clear();
            (_restoredTo, _open.IsVisible) = (target, true);
            Frame.Message.Show(report.ErrorCount == 0 ? F("{0} wiederhergestellt.", "{0} restored.", Ui.Files(report.Files))
                    : F("{0} wiederhergestellt, {1:N0} Hinweise: {2}", "{0} restored, {1:N0} notes: {2}", Ui.Files(report.Files), report.ErrorCount, report.Errors.FirstOrDefault() ?? ""),
                report.ErrorCount == 0 ? MatInfoSeverity.Success : MatInfoSeverity.Warning);
        }
        finally
        {
            _run = null;
            (_bar.IsVisible, _cancel.IsVisible) = (false, false);
            Count();
            foreach (var box in _rows.Children.OfType<Grid>().Select(row => (row.Children[0] as StackPanel)?.Children[0]).OfType<CheckBox>()) if (_chosen.Count == 0) box.IsChecked = false;
        }
    });
}
