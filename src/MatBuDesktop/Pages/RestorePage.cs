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
    private readonly Button _restore, _cancel;
    private readonly TextBlock _count = Ui.Text("", "MatText.Muted");
    private readonly ProgressBar _bar = new() { IsVisible = false };
    private CancellationTokenSource? _listing, _run;
    private string _folder = "";

    /// <param name="from">A folder with backups that belongs to no job of this computer.</param>
    public RestorePage(MainWindow window, BackupJob? from = null) : base(window, T("Wiederherstellen", "Restore"), T("Wähle Dateien oder Ordner und lege sie in einen Ordner deiner Wahl.", "Choose files or folders and put them into a folder of your choice."))
    {
        _restore = Ui.Button("restore", T("In einen Ordner …", "Into a folder …"), () => _ = PickFolderAsync(T("Wohin wiederherstellen?", "Restore into which folder?"), folder => _ = RestoreAsync(folder)), isPrimary: true);
        _cancel = Ui.Button("x", T("Abbrechen", "Cancel"), () => _run?.Cancel());
        _cancel.IsVisible = false;
        _count.VerticalAlignment = VerticalAlignment.Center;
        _computer.SelectionChanged += (_, _) => ShowVersions();
        _version.SelectionChanged += (_, _) =>
        {
            _chosen.Clear();
            Go("");
        };
        List<BackupJob> sources = [.. window.Backups.Jobs.Select(item => item.Job)];
        if (window.Core.IsConnected && window.Backups.OfServer is null) sources.Add(new BackupJob { Name = "MatBu" });
        if (from is not null) sources.Insert(0, from);
        if (sources.Count == 0)
        {
            // Nothing set up here yet: the backup of an earlier computer can still be read.
            Say(T("Es gibt noch keine Sicherung.", "There is no backup yet."));
            var find = Ui.Button("folder", T("Sicherung öffnen …", "Open a backup …"), () => _ = PickFolderAsync(T("Wo liegt die Sicherung?", "Where is the backup?"), window.RestoreFrom), isPrimary: true);
            Body.Children.AddRange([Ui.Card(_rows, 8), new WrapPanel { Children = { find } }]);
            return;
        }
        Body.Children.AddRange([
            new WrapPanel { ItemSpacing = 12, LineSpacing = 8, Children = { _source, _computer, _version } }, _way, Ui.Card(_rows, 8), _bar,
            new WrapPanel { ItemSpacing = 12, LineSpacing = 8, Children = { _restore, _cancel, _count } }]);
        Count();
        _source.ItemsSource = sources.Select(item => new Choice(item.Name, item)).ToList();
        _source.IsVisible = sources.Count > 1;
        _source.SelectionChanged += (_, _) => _ = TryAsync(LoadAsync);
        _source.SelectedIndex = 0;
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
        if ((_source.SelectedItem as Choice)?.Value != source) return;
        var computers = all.Where(item => item.Versions.Count > 0).OrderByDescending(item => item.IsThis).ToList();
        _computer.ItemsSource = computers.Select(item => new Choice(item.IsThis ? item.Name + T(" (dieser)", " (this one)") : item.Name, item)).ToList();
        _computer.SelectedIndex = computers.Count > 0 ? 0 : -1;
        if (computers.Count == 0) Say(T("Es gibt noch keine Sicherung.", "There is no backup yet."));
    }

    private void ShowVersions()
    {
        if ((_computer.SelectedItem as Choice)?.Value is not Computer computer) return;
        _version.ItemsSource = computer.Versions.OrderByDescending(item => item.Date).Select(item => new Choice(Ui.When(item.Date), item)).ToList();
        _version.SelectedIndex = 0;
    }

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
            Message.Show(report.ErrorCount == 0 ? F("{0} wiederhergestellt.", "{0} restored.", Ui.Files(report.Files))
                    : F("{0} wiederhergestellt, {1:N0} Hinweise: {2}", "{0} restored, {1:N0} notes: {2}", Ui.Files(report.Files), report.ErrorCount, report.Errors.FirstOrDefault() ?? ""),
                report.ErrorCount == 0 ? InfoSeverity.Success : InfoSeverity.Warning, T("Ordner öffnen", "Open the folder"), () => Ui.OpenExternal(target));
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
