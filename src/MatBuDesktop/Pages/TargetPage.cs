using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MatBuDesktop.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>The first question of every backup: into a folder, to a share, or to a MatBu server.</summary>
internal sealed class TargetPage : Page
{
    /// <summary>A share that is away can let the system wait for minutes.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    private readonly ChoiceCards _kind;
    private readonly TextBox _path = new();
    private readonly MatFormField _field = new();
    private readonly MatFormFields _fields = new();
    private readonly TextBlock _server = Ui.Text("", "MatText.Muted");
    private readonly CheckBox _encrypt = new() { Content = Ui.Choice(T("Sicherungen verschlüsseln", "Encrypt the backups"), T("Nur mit deinem Schlüssel lesbar. Das lässt sich später nicht ändern.", "Only your key can read them. This cannot be changed later.")) };
    private readonly Button _next;
    private bool _isLooking;

    /// <param name="chosen">Back from the key of a new target: what was chosen for it.</param>
    public TargetPage(MainWindow window, BackupJob? chosen = null, bool isEncrypted = false) : base(window, T("Wohin soll gesichert werden?", "Where should the backup go?"), T("Wähle ein Ziel. Weitere kannst du später hinzufügen.", "Choose a target. You can add more later."))
    {
        List<CardChoice> choices =
        [
            new(TargetKind.Folder, Ui.IconOf(TargetKind.Folder), Ui.NameOf(TargetKind.Folder), T("USB-Platte oder ein Ordner auf diesem Computer.", "A USB drive or a folder of this computer.")),
            new(TargetKind.Share, Ui.IconOf(TargetKind.Share), Ui.NameOf(TargetKind.Share), T("Eine Freigabe auf dem NAS (SMB).", "A share on the NAS (SMB)."))
        ];
        // There is one backup per computer on a server.
        if (window.Backups.OfServer is null) choices.Add(new(TargetKind.Server, Ui.IconOf(TargetKind.Server), Ui.NameOf(TargetKind.Server), T("Über Netzwerk oder Internet. Die Adresse hat dein Admin.", "Over the network or the internet. Your admin has the address.")));
        _kind = new ChoiceCards(T("Art", "Kind"), choices);
        _path.KeyDown += (_, pressed) => { if (pressed.Key == Key.Enter) Next(); };
        var pick = Ui.Button("folder-open", T("Auswählen", "Choose"), () => _ = PickFolderAsync(T("Wohin sichern?", "Back up to which folder?"), folder => _path.Text = folder));
        pick.Margin = new Thickness(8, 0, 0, 0);
        _field.Content = new DockPanel { Children = { pick.Docked(Dock.Right), _path } };
        _fields.Register("path", _field);
        Frame.Body = MatPage.FormBody(new StackPanel { Spacing = 14, Children = { new MatFormField { Label = T("Art", "Kind"), Content = _kind }, _field, _encrypt, _server } }, 800);

        _next = Ui.Button("chevron-right", T("Weiter", "Next"), Next, isPrimary: true);
        var bar = new MatActionBar { Children = { _next } };
        if (window.Backups.Jobs.Count > 0) bar.Children.Add(Ui.Button("back", T("Zurück", "Back"), () => window.Go(MainWindow.Place.Targets)));
        bar.Children.Add(Ui.Button("restore", T("Vorhandene Sicherung öffnen", "Open an existing backup"), () => _ = OpenBackupAsync()));
        Frame.SetFooter(bar);
        _kind.SelectionChanged += (_, _) => ShowKind();
        _kind.Chosen = chosen?.Kind ?? TargetKind.Folder;
        if (chosen is not null) (_path.Text, _encrypt.IsChecked) = (chosen.Target, isEncrypted);
    }

    private TargetKind Kind => _kind.Chosen is TargetKind kind ? kind : TargetKind.Folder;

    internal void Choose(TargetKind kind) => _kind.Chosen = kind;
    internal string Path { set => _path.Text = value; }
    internal bool IsEncrypted { set => _encrypt.IsChecked = value; }
    internal string? Problem => _field.Error;

    private void ShowKind()
    {
        Frame.Message.Hide();
        _fields.Clear();
        var isShare = Kind == TargetKind.Share;
        (_field.IsVisible, _encrypt.IsVisible, _server.IsVisible) = (Kind != TargetKind.Server, Kind != TargetKind.Server, Kind == TargetKind.Server);
        _field.Label = isShare ? T("Netzwerkpfad", "Network path") : T("Ordner", "Folder");
        _field.Hint = !isShare ? null : OperatingSystem.IsMacOS() ? T("Verbinde die Freigabe zuerst im Finder und wähle sie dann hier aus.", "Connect the share in the Finder first, then choose it here.")
            : OperatingSystem.IsLinux() ? T("Binde die Freigabe zuerst im System ein und wähle sie dann hier aus.", "Mount the share in the system first, then choose it here.")
            : T("MatBu nutzt deine Anmeldung von Windows.", "MatBu uses the sign-in of Windows.");
        _path.Watermark = isShare ? OperatingSystem.IsMacOS() ? "/Volumes/Backup" : OperatingSystem.IsLinux() ? "/mnt/backup" : @"\\nas\backup" : "";
        _server.Text = Window.Core.IsConnected ? F("Verbunden mit {0}.", "Connected to {0}.", Window.Core.Settings.Read().Server) : T("Als Nächstes meldest du dich im Browser an.", "Next you sign in with the browser.");
    }

    internal void Next() => _ = NextAsync();

    internal Task NextAsync() => TryAsync(async () =>
    {
        if (_isLooking) return;
        if (Kind == TargetKind.Server)
        {
            Window.Go(Window.Core.IsConnected ? MainWindow.Place.Job : MainWindow.Place.Connect, Window.Core.IsConnected ? new BackupJob() : null);
            return;
        }
        var (path, isShare) = ((_path.Text ?? "").Trim(), Kind == TargetKind.Share);
        if (path.Length == 0 || !System.IO.Path.IsPathFullyQualified(path))
        {
            _fields.ShowError("path", isShare ? T("Gib den ganzen Pfad der Freigabe an.", "Enter the whole path of the share.") : T("Wähle einen Ordner aus.", "Choose a folder."));
            return;
        }
        _fields.Clear();
        _isLooking = true;
        _next.IsEnabled = false;
        try
        {
            var target = await Task.Run(() => Directory.Exists(path) ? FolderPlace.TargetOf(path) : null, Left).WaitAsync(Patience, Left);
            if (target is null)
            {
                ShowMissing(path);
                return;
            }
            var (job, isEncrypted) = (new BackupJob { Target = target, IsShare = isShare, EveryHours = 24 }, _encrypt.IsChecked == true);
            // A drive that sleeps takes its time, but it is there.
            var look = await Task.Run(() => new FolderPlace(Window.Core, job).LookAsync(Left), Left).WaitAsync(Patience * 4, Left);
            if (look.IsLocked) Window.Show(MainWindow.Place.Key, new UnlockPage(Window, job, isNew: true, isEncrypted));
            else if (isEncrypted && look is { IsUsed: true, KeyId: "" }) _fields.ShowError("path", T("Hier liegen schon lesbare Sicherungen dieses Computers. Wähle zum Verschlüsseln einen anderen Ordner.", "Here are readable backups of this computer already. Choose another folder for encrypted ones."));
            else Window.SetUp(job, look.KeyId, isEncrypted);
        }
        catch (TimeoutException) { ShowMissing(path); }
        finally { (_isLooking, _next.IsEnabled) = (false, true); }
    });

    private void ShowMissing(string path) => _fields.ShowError("path", F("„{0}“ ist nicht erreichbar.", "“{0}” cannot be reached.", path));
}
