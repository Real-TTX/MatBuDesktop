using Avalonia.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;

namespace MatBuDesktop.Pages;

/// <summary>The first question of every backup: to a MatBu, or without one to a drive or a share.</summary>
internal sealed class TargetPage : Page
{
    public TargetPage(MainWindow window) : base(window, T("Wohin soll gesichert werden?", "Where should the backup go?"))
    {
        var rows = new StackPanel { Spacing = 12 };
        if (window.Backups.OfServer is null)
            rows.Children.Add(Choice("server", T("Auf ein MatBu", "To a MatBu"), T("Über Netzwerk oder Internet. Die Adresse bekommst du von deinem Admin.", "Over the network or the internet. Your admin gives you the address."), T("Verbinden", "Connect"),
                () => window.Go(window.Core.IsConnected ? MainWindow.Place.Job : MainWindow.Place.Connect, new BackupJob())));
        rows.Children.Add(Choice("hard-drive", T("Auf ein Laufwerk oder NAS", "To a drive or NAS"), T("USB-Platte, Netzwerkordner oder ein anderer Ordner. Ohne Server.", "A USB drive, a network folder or any other folder. Without a server."), T("Ordner wählen", "Choose a folder"),
            () => _ = PickFolderAsync(T("Wohin sichern?", "Back up to which folder?"), Take)));
        Body.Children.Add(rows);
        var foot = new WrapPanel { ItemSpacing = 12, LineSpacing = 8, Children = { Ui.Button("restore", T("Nur wiederherstellen", "Only restore"), () => _ = PickFolderAsync(T("Wo liegt die Sicherung?", "Where is the backup?"), window.RestoreFrom)) } };
        if (window.Backups.Jobs.Count > 0) foot.Children.Add(Ui.Button("x", T("Abbrechen", "Cancel"), () => window.Go(MainWindow.Place.Overview)));
        Body.Children.Add(foot);
    }

    internal void Take(string folder) => Window.Go(MainWindow.Place.Job, new BackupJob { Target = FolderPlace.TargetOf(folder), EveryHours = 24 });

    private static Border Choice(string icon, string title, string text, string button, Action click) =>
        Ui.Card(Ui.Row(Ui.Glyph(icon, "Mat.Accent", 28), title, text, Ui.Button("chevron-right", button, click, isPrimary: true), wraps: true), 14);
}
