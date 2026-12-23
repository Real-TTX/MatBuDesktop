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
        if (App.StartsWithComputer is not { } autostart) return;
        var start = new ToggleSwitch { IsChecked = autostart.IsOn, OnContent = "", OffContent = "" };
        start.IsCheckedChanged += (_, _) => _ = TryAsync(() => { autostart.Set(start.IsChecked == true); return Task.CompletedTask; });
        Body.Children.Insert(Body.Children.Count - 1, Ui.Card(new MatSettingRow { Title = T("Beim Anmelden starten", "Start when signing in"), Description = T("Nur so wird regelmäßig gesichert.", "Only then it backs up regularly."), Content = start }));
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
