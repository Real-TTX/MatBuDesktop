using Avalonia.Controls;
using MatBuDesktop.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>Asks for the key of encrypted backups: of a target whose key this computer has lost, or of one that is being added and has some already.</summary>
internal sealed class UnlockPage : Page
{
    private readonly BackupJob _job;
    private readonly bool _isNew, _isEncrypted;
    private readonly KeyEntry _key;
    private readonly Button _unlock;

    /// <param name="isEncrypted">For a new target: whether the person has chosen encryption, for the way back.</param>
    public UnlockPage(MainWindow window, BackupJob job, bool isNew = false, bool isEncrypted = false) : base(window, T("Schlüssel eingeben", "Enter the key"), isNew
        ? F("In „{0}“ liegen verschlüsselte Sicherungen von „{1}“.", "“{0}” holds encrypted backups of “{1}”.", job.Target, MatBuApp.ComputerName)
        : F("Die Sicherungen in „{0}“ sind verschlüsselt, und ihr Schlüssel fehlt hier.", "The backups in “{0}” are encrypted and their key is missing here.", job.Target))
    {
        (_job, _isNew, _isEncrypted) = (job, isNew, isEncrypted);
        _key = new KeyEntry(Unlock);
        _unlock = Ui.Button("key", T("Entsperren", "Unlock"), Unlock, isPrimary: true);
        var bar = new MatActionBar { Children = { _unlock } };
        if (isNew) bar.Children.Add(Ui.Button("chevron-right", T("Ohne Schlüssel neu anfangen", "Begin anew without the key"), Skip));
        bar.Children.Add(Ui.Button("back", T("Zurück", "Back"), () =>
        {
            if (isNew) window.Show(MainWindow.Place.Target, new TargetPage(window, job, isEncrypted));
            else window.Go(MainWindow.Place.Targets);
        }));
        Frame.Body = MatPage.FormBody(_key, 720);
        Frame.SetFooter(bar);
    }

    internal string Key { set => _key.Text = value; }
    internal string? Problem => _key.Problem;

    /// <summary>What was there stays, and the new backups lie beside it with a new key: next to encrypted ones nothing readable begins.</summary>
    internal void Skip() => Window.SetUp(_job, "", isEncrypted: true);

    private void Unlock() => _ = UnlockAsync();

    internal Task UnlockAsync() => TryAsync(async () =>
    {
        if (!_unlock.IsEnabled) return;
        _unlock.IsEnabled = false;
        try
        {
            var place = new FolderPlace(Window.Core, _job);
            var keyId = "";
            if (!await _key.UseAsync(async text =>
                {
                    if (_isNew) keyId = (await Task.Run(() => place.UnlockOwnAsync(text, Left), Left)).KeyId;
                    else await Task.Run(() => place.UnlockAsync(text, isOnlyThis: true, Left), Left);
                })) return;
            if (_isNew) Window.SetUp(_job, keyId, _isEncrypted);
            else
            {
                await Window.Backups.RefreshAsync(Left);
                Window.Go(MainWindow.Place.Overview);
            }
        }
        finally { _unlock.IsEnabled = true; }
    });
}
