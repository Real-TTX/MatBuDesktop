using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Dialogs;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>One backup: what, how often and, without a server, for how long. For a new one and for changing it.</summary>
internal sealed class JobPage : Page
{
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    private static readonly Dictionary<string, long> Sizes = new(Same);
    private readonly StackPanel _rows = new();
    private readonly TextBlock _sum = Ui.Text("", "MatText.Muted");
    private readonly List<(string Path, CheckBox Box)> _boxes = [];
    private readonly Button _start;
    private readonly TextBox _name = new() { MinWidth = 230 };
    private readonly ComboBox _every, _keep;
    private readonly BackupJob _job;
    private readonly bool _isNew;
    private long _room;

    private static readonly int[] Hours = [1, 4, 24, 0], Days = [30, 90, 365, 0];

    public JobPage(MainWindow window, BackupJob job) : base(window, window.Backups.Find(job.Id) is null ? T("Was soll gesichert werden?", "What should be backed up?") : job.Name,
        F("Nach {0}. Unterordner sind immer dabei, Papierkorb und Zwischenspeicher nie.", "To {0}. Subfolders always come along, the bin and temporary files never do.", job.IsLocal ? job.Target : window.Core.Settings.Read().Server))
    {
        (_job, _isNew) = (job, window.Backups.Find(job.Id) is null);
        _start = Ui.Button(_isNew ? "upload" : "check", _isNew ? T("Sicherung starten", "Start the backup") : T("Speichern", "Save"), Save, isPrimary: true);
        _sum.VerticalAlignment = VerticalAlignment.Center;
        _every = Box(Hours, job.EveryHours, Every);
        _keep = Box(Days, job.KeepDays, days => days == 0 ? T("Für immer", "For ever") : days == 365 ? T("1 Jahr", "1 year") : F("{0} Tage", "{0} days", days));
        _name.Text = job.Name.Length > 0 ? job.Name : Backups.NameOf(job.Target);

        var options = new StackPanel { Spacing = 14, Children = { new MatSettingRow { Title = T("Wie oft", "How often"), Description = T("Wenn der Computer an ist.", "While the computer is on."), Content = _every } } };
        if (job.IsLocal) options.Children.Add(new MatSettingRow { Title = T("Alte Stände aufheben", "Keep old versions"), Description = T("Die letzten drei bleiben immer.", "The last three always stay."), Content = _keep });
        options.Children.Add(new MatSettingRow { Title = T("Name", "Name"), Content = _name });
        var buttons = new WrapPanel { ItemSpacing = 12, LineSpacing = 8, Children = { _start, Ui.Button("x", T("Abbrechen", "Cancel"), () => window.Go(MainWindow.Place.Overview)) } };
        if (!_isNew) buttons.Children.Add(Ui.Button("trash", T("Löschen", "Delete"), () => _ = DeleteAsync()));
        Body.Children.AddRange([Ui.Card(_rows, 8), new WrapPanel { ItemSpacing = 12, LineSpacing = 8, Children = { Ui.Button("plus", T("Anderer Ordner", "Other folder"), () => _ = PickAsync()), _sum } }, Ui.Card(options), buttons]);

        // A second backup most likely is about the same folders.
        var chosen = !_isNew ? job.Folders : window.Backups.Jobs.FirstOrDefault()?.Job.Folders ?? [.. Known().Take(1)];
        foreach (var folder in Known().Concat(chosen).Distinct(Same)) Add(folder, chosen.Contains(folder, Same));
        if (_isNew && IsOnSameDrive(job.Target, chosen)) Message.Show(T("Das Ziel liegt auf derselben Platte. Geht sie kaputt, ist auch die Sicherung weg.", "The target is on the same disk. If it breaks, the backup is gone as well."), Controls.InfoSeverity.Warning);
        Sum();
        _ = AskRoomAsync();
    }

    private static ComboBox Box(int[] values, int value, Func<int, string> text) => new() { MinWidth = 230, ItemsSource = values.Select(text).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(values, value)) };

    internal static string Every(int hours) => hours switch
    {
        0 => T("Nur von Hand", "Only by hand"),
        1 => T("Jede Stunde", "Every hour"),
        24 => T("Einmal am Tag", "Once a day"),
        _ => F("Alle {0} Stunden", "Every {0} hours", hours)
    };

    private static bool IsOnSameDrive(string target, IEnumerable<string> folders)
    {
        if (target.Length == 0) return false;
        string DriveOf(string path) => OperatingSystem.IsWindows() ? Path.GetPathRoot(Path.GetFullPath(path)) ?? "" : path.StartsWith("/Volumes/", StringComparison.Ordinal) ? path.Split('/')[2] : "";
        return folders.Any(folder => Same.Equals(DriveOf(folder), DriveOf(target)));
    }

    private async Task AskRoomAsync()
    {
        try
        {
            var place = await Task.Run(() => Window.Core.PlaceOf(_job).StatusAsync(Left), Left);
            _room = place.LimitBytes > 0 ? place.LimitBytes : place.FreeBytes is { } free ? free + place.UsedBytes : 0;
            Sum();
        }
        // Only for a hint; the backup itself says what is wrong.
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or IOException or UnauthorizedAccessException or NotConnectedException or Core.Server.MatBuException or MatBu.Services.Repository.RepositoryException) { }
    }

    /// <summary>What the page offers. A test must never see, let alone back up, the real folders of whoever runs it.</summary>
    internal static Func<List<string>> Known { get; set; } = OwnFolders;

    /// <summary>The folders everybody has, as far as they are there.</summary>
    private static List<string> OwnFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return [.. new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(home, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos)
        }.Where(folder => folder.Length > 0 && !Same.Equals(folder, home) && Directory.Exists(folder)).Distinct(Same)];
    }

    internal void Add(string folder, bool isChosen)
    {
        if (_boxes.Exists(item => Same.Equals(item.Path, folder))) return;
        var size = Ui.Text("…", "MatText.Muted", wraps: false);
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) is { Length: > 0 } last ? last : folder;
        var box = new CheckBox { IsChecked = isChosen, Content = Ui.Row(Ui.Glyph("folder", "Mat.Accent"), name, folder, size), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(10, 0) };
        Avalonia.Automation.AutomationProperties.SetName(box, name);
        _boxes.Add((folder, box));
        _rows.Children.Add(box);
        box.IsCheckedChanged += (_, _) => Sum();
        _ = MeasureAsync(folder, size);
    }

    private async Task MeasureAsync(string folder, TextBlock size)
    {
        try
        {
            if (!Sizes.TryGetValue(folder, out var bytes)) Sizes[folder] = bytes = await FolderSize.MeasureAsync(folder, Left);
            size.Text = Directory.Exists(folder) ? Ui.Size(bytes) : T("nicht da", "not there");
            Sum();
        }
        catch (OperationCanceledException) { }
    }

    private List<string> Chosen => [.. _boxes.Where(item => item.Box.IsChecked == true).Select(item => item.Path)];

    private void Sum()
    {
        var bytes = Chosen.Sum(folder => Sizes.GetValueOrDefault(folder));
        _start.IsEnabled = Chosen.Count > 0;
        _sum.Text = F("{0} ausgewählt", "{0} chosen", Ui.Size(bytes)) + (_room > 0 && bytes > _room ? T(", dein Platz reicht nicht für alles", ", your room is not enough for all of it") : "");
    }

    internal void Save() => _ = TryAsync(() =>
    {
        var saved = Window.Backups.Save(_job with { Folders = Chosen, EveryHours = Hours[_every.SelectedIndex], KeepDays = Days[_keep.SelectedIndex], Name = _name.Text ?? "" });
        if (_isNew)
        {
            saved.Start();
            // The setup of Windows asks; a Mac has none, and without it nothing is backed up after the next start.
            if (OperatingSystem.IsMacOS()) App.StartsWithComputer?.Set(true);
        }
        Window.Go(MainWindow.Place.Overview);
        return Task.CompletedTask;
    });

    private Task DeleteAsync() => TryAsync(async () =>
    {
        if (!await ConfirmDialog.AskAsync(Window, F("„{0}“ löschen?", "Delete “{0}”?", _job.Name), T("Es wird nicht mehr gesichert. Was schon gesichert ist, bleibt am Ziel liegen.", "Nothing is backed up any more. What has been backed up stays at the target."), T("Löschen", "Delete"), isDestructive: true)) return;
        await Window.Backups.RemoveAsync(_job.Id);
        Window.Go(MainWindow.Place.Overview);
    });

    private Task PickAsync() => TryAsync(async () =>
    {
        foreach (var picked in await Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { AllowMultiple = true, Title = T("Ordner sichern", "Back up a folder") }))
        {
            if (picked.TryGetLocalPath() is not { } path) continue;
            // Says at once when a folder cannot be backed up, for example one of the network.
            ComputerPaths.ToBackup(path);
            Add(path, true);
        }
        Sum();
    });
}
