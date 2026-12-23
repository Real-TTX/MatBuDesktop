using Avalonia.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Dialogs;
using MatDesktop;

namespace MatBuDesktop.Pages;

internal sealed class SettingsPage : Page
{
    private static readonly int[] Hours = [1, 4, 24, 0];

    public SettingsPage(MainWindow window) : base(window, T("Einstellungen", "Settings"))
    {
        var settings = window.Core.Settings.Read();
        var every = new ComboBox { MinWidth = 190, ItemsSource = Hours.Select(Every).ToList(), SelectedIndex = Math.Max(0, Array.IndexOf(Hours, settings.EveryHours)) };
        every.SelectionChanged += (_, _) => { if (every.SelectedIndex >= 0) window.Backup.SetEvery(Hours[every.SelectedIndex]); };
        var language = new MatLanguageRow { ShowLine = false };
        language.Show(settings.Language.Length > 0 ? settings.Language : null);
        language.LanguageChanged += (_, value) => window.Core.Settings.Update(item => item with { Language = value ?? "" });
        language.RestartRequested += (_, _) => { if (MatRestart.Start()) (Avalonia.Application.Current as App)?.Quit(); };
        Body.Children.AddRange([
            Ui.Text(T("Verbindungen", "Connections"), "MatText.SectionTitle"),
            Ui.Card(new MatSettingRow
            {
                Title = settings.Server, Description = T("Angemeldet als ", "Signed in as ") + settings.AccountName, Content = Ui.Button("logout", T("Trennen", "Disconnect"), () => _ = DisconnectAsync())
            }),
            Ui.Text(T("Sichern", "Back up"), "MatText.SectionTitle"),
            Ui.Card(new MatSettingRow { Title = T("Wie oft", "How often"), Description = T("Wenn der Computer an ist.", "While the computer is on."), Content = every }),
            Ui.Text(T("Programm", "Program"), "MatText.SectionTitle"),
            Ui.Card(language)
        ]);
        if (App.StartsWithComputer is not { } autostart) return;
        var start = new ToggleSwitch { IsChecked = autostart.IsOn, OnContent = "", OffContent = "" };
        start.IsCheckedChanged += (_, _) => _ = TryAsync(() => { autostart.Set(start.IsChecked == true); return Task.CompletedTask; });
        Body.Children.Insert(Body.Children.Count - 1, Ui.Card(new MatSettingRow { Title = T("Beim Anmelden starten", "Start when signing in"), Description = T("Nur so wird regelmäßig gesichert.", "Only then it backs up regularly."), Content = start }));
    }

    internal static string Every(int hours) => hours switch
    {
        0 => T("Nur von Hand", "Only by hand"),
        1 => T("Jede Stunde", "Every hour"),
        24 => T("Einmal am Tag", "Once a day"),
        _ => F("Alle {0} Stunden", "Every {0} hours", hours)
    };

    private Task DisconnectAsync() => TryAsync(async () =>
    {
        if (await ConfirmDialog.AskAsync(Window, T("Computer trennen?", "Disconnect this computer?"),
                T("Es wird nicht mehr gesichert. Die vorhandenen Sicherungen bleiben in MatBu.", "Nothing is backed up any more. The backups so far stay in MatBu."), T("Trennen", "Disconnect"), isDestructive: true))
            await Window.Backup.DisconnectAsync(Left);
    });
}
