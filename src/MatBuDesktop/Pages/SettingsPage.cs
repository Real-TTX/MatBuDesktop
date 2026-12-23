using Avalonia.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Dialogs;
using MatDesktop;

namespace MatBuDesktop.Pages;

internal sealed class SettingsPage : Page
{
    public SettingsPage(MainWindow window) : base(window, T("Einstellungen", "Settings"))
    {
        var settings = window.Core.Settings.Read();
        var language = new MatLanguageRow { ShowLine = false };
        language.Show(settings.Language.Length > 0 ? settings.Language : null);
        language.LanguageChanged += (_, value) => window.Core.Settings.Update(item => item with { Language = value ?? "" });
        language.RestartRequested += (_, _) => { if (MatRestart.Start()) (Avalonia.Application.Current as App)?.Quit(); };
        Body.Children.AddRange([
            Ui.Text(T("Verbindungen", "Connections"), "MatText.SectionTitle"),
            Ui.Card(window.Core.IsConnected
                ? new MatSettingRow { Title = settings.Server, Description = T("Angemeldet als ", "Signed in as ") + settings.AccountName, Content = Ui.Button("logout", T("Trennen", "Disconnect"), () => _ = DisconnectAsync()) }
                : new MatSettingRow { Title = "MatBu", Description = T("Nicht verbunden", "Not connected"), Content = Ui.Button("login", T("Verbinden", "Connect"), () => window.Go(MainWindow.Place.Connect)) }),
            Ui.Text(T("Programm", "Program"), "MatText.SectionTitle"),
            Ui.Card(language)
        ]);
        if (LauncherLink.IsManaged)
            Body.Children.Add(Ui.Card(new MatSettingRow { Title = "Updates", Description = T("MatLauncher hält MatBu aktuell.", "MatLauncher keeps MatBu up to date."), Content = Ui.Button("external", T("Im MatLauncher zeigen", "Show in MatLauncher"), () => LauncherLink.ShowInLauncher()) }));
        else if (Updater.CanUpdate && (Avalonia.Application.Current as App)?.Updater is { } updater) Body.Children.Add(Ui.Card(UpdateRows(updater)));
        if (App.StartsWithComputer is not { } autostart) return;
        var start = new ToggleSwitch { IsChecked = autostart.IsOn, OnContent = "", OffContent = "" };
        start.IsCheckedChanged += (_, _) => _ = TryAsync(() => { autostart.Set(start.IsChecked == true); return Task.CompletedTask; });
        Body.Children.Insert(Body.Children.Count - 1, Ui.Card(new MatSettingRow { Title = T("Beim Anmelden starten", "Start when signing in"), Description = T("Nur so wird regelmäßig gesichert.", "Only then it backs up regularly."), Content = start }));
    }

    private StackPanel UpdateRows(Updater updater)
    {
        var itself = new ToggleSwitch { IsChecked = Window.Core.Settings.Read().UpdatesItself, OnContent = "", OffContent = "" };
        itself.IsCheckedChanged += (_, _) => Window.Core.Settings.Update(item => item with { UpdatesItself = itself.IsChecked == true });
        var state = new MatSettingRow { Title = App.Version };
        void Show(string text)
        {
            state.Description = text;
            state.Content = updater.Found is { } found
                ? Ui.Button("download", F("{0} installieren", "Install {0}", found.Version), () => _ = InstallAsync(), isPrimary: true)
                : Ui.Button("refresh", T("Nach Updates suchen", "Look for updates"), () => _ = CheckAsync());
        }
        Task CheckAsync() => TryAsync(async () => Show(await updater.CheckAsync() ? T("Es gibt eine neue Version.", "There is a new version.") : T("MatBu ist aktuell.", "MatBu is up to date.")));
        Task InstallAsync() => TryAsync(async () =>
        {
            state.Description = T("Wird geladen, danach startet MatBu neu …", "Loading, then MatBu starts again …");
            state.Content = null;
            try { await updater.InstallAsync(withWindow: true); }
            catch
            {
                Show("");
                throw;
            }
        });
        Show(updater.Found is null ? "" : T("Es gibt eine neue Version.", "There is a new version."));
        return new StackPanel { Spacing = 14, Children = { new MatSettingRow { Title = T("Automatisch aktualisieren", "Update automatically"), Description = T("Nie während einer Sicherung.", "Never during a backup."), Content = itself }, state } };
    }

    private Task DisconnectAsync() => TryAsync(async () =>
    {
        if (await ConfirmDialog.AskAsync(Window, T("Computer trennen?", "Disconnect this computer?"),
                T("Auf dieses MatBu wird nicht mehr gesichert. Die vorhandenen Sicherungen bleiben dort.", "Nothing is backed up to this MatBu any more. The backups so far stay there."), T("Trennen", "Disconnect"), isDestructive: true))
        {
            await Window.Backups.DisconnectAsync(Left);
            Window.Go(MainWindow.Place.Overview);
        }
    });
}
