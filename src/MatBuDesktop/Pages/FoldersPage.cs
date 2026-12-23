using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using MatBuDesktop.Core.Business;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>What is backed up. The first time the choice waits for the button, later a tick counts at once.</summary>
internal sealed class FoldersPage : Page
{
    private static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    private static readonly Dictionary<string, long> Sizes = new(Same);
    private readonly StackPanel _rows = new();
    private readonly TextBlock _sum = Ui.Text("", "MatText.Muted");
    private readonly List<(string Path, CheckBox Box)> _boxes = [];
    private readonly Button _start;
    private readonly bool _isFirst;
    private long _room;

    public FoldersPage(MainWindow window) : base(window, window.Core.Settings.Read().Folders.Count == 0 ? T("Was soll gesichert werden?", "What should be backed up?") : T("Ordner", "Folders"),
        T("Unterordner sind immer dabei. Papierkorb und Zwischenspeicher nie.", "Subfolders always come along. The bin and temporary files never do."))
    {
        var chosen = window.Core.Settings.Read().Folders;
        _isFirst = chosen.Count == 0;
        _start = Ui.Button("upload", T("Sicherung starten", "Start the backup"), Begin, isPrimary: true);
        _start.IsVisible = _isFirst;
        _sum.VerticalAlignment = VerticalAlignment.Center;
        Body.Children.AddRange([Ui.Card(_rows, 8), new WrapPanel { ItemSpacing = 12, LineSpacing = 8, Children = { _start, Ui.Button("plus", T("Anderer Ordner", "Other folder"), () => _ = PickAsync()), _sum } }]);
        foreach (var folder in Known().Concat(chosen).Distinct(Same)) Add(folder, _isFirst ? folder == Known().FirstOrDefault() : chosen.Contains(folder, Same));
        Sum();
    }

    public override void Show(ComputerStatus status)
    {
        if (status.Server?.LimitBytes is not { } room || room == _room) return;
        _room = room;
        Sum();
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
        box.IsCheckedChanged += (_, _) => Choose();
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

    private void Choose()
    {
        Sum();
        if (_isFirst) return;
        if (Chosen.Count == 0)
        {
            Message.Show(T("Mindestens ein Ordner muss gewählt sein.", "At least one folder has to be chosen."), Controls.InfoSeverity.Warning);
            return;
        }
        _ = TryAsync(() => { Window.Backup.SetFolders(Chosen); return Task.CompletedTask; });
    }

    private void Sum()
    {
        var bytes = Chosen.Sum(folder => Sizes.GetValueOrDefault(folder));
        _start.IsEnabled = Chosen.Count > 0;
        _sum.Text = F("{0} ausgewählt", "{0} chosen", Ui.Size(bytes)) + (_room > 0 && bytes > _room ? T(", dein Platz reicht nicht für alles", ", your room is not enough for all of it") : "");
    }

    internal void Begin() => _ = TryAsync(() =>
    {
        Window.Backup.SetFolders(Chosen);
        Window.Backup.Start();
        // The setup of Windows asks; a Mac has none, and without it nothing is backed up after the next start.
        if (OperatingSystem.IsMacOS()) App.StartsWithComputer?.Set(true);
        Window.Go(MainWindow.Place.Overview);
        return Task.CompletedTask;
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
        Choose();
    });
}
