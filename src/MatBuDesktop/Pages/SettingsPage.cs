using Avalonia;
using Avalonia.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Dialogs;
using MatDesktop;

namespace MatBuDesktop.Pages;

internal enum SettingsTab { General, Connections, Updates, Advanced }

/// <summary>Everything here is in force at once.</summary>
internal sealed class SettingsPage : Page
{
    private static readonly string[] Themes = ["", "light", "dark"];
    private readonly TabControl _tabs = new();
    private readonly StackPanel _connections = new();
    private readonly TextBlock _checked = Ui.Text("");
    private readonly Button _check, _install;
    private string? _shown;
    private bool _isInstalling;

    public SettingsPage(MainWindow window) : base(window, T("Einstellungen", "Settings"), T("Die Einstellungen dieses Computers.", "The settings of this computer."))
    {
        var settings = window.Core.Settings.Read();
        var theme = new ComboBox { MinWidth = 220, ItemsSource = new[] { T("Wie das System", "Like the system"), T("Hell", "Light"), T("Dunkel", "Dark") }, SelectedIndex = Math.Max(0, Array.IndexOf(Themes, settings.Theme)) }.Named(T("Erscheinungsbild", "Appearance"));
        theme.SelectionChanged += (_, _) =>
        {
            var chosen = Themes[Math.Max(0, theme.SelectedIndex)];
            window.Core.Settings.Update(item => item with { Theme = chosen });
            App.UseTheme(chosen);
        };
        var language = new MatLanguageRow();
        language.Show(settings.Language.Length > 0 ? settings.Language : null);
        language.LanguageChanged += (_, value) => window.Core.Settings.Update(item => item with { Language = value ?? "" });
        language.RestartRequested += (_, _) => { if (MatRestart.Start()) (Application.Current as App)?.Quit(); };
        List<Control> general = [new MatSettingRow { Title = T("Erscheinungsbild", "Appearance"), Content = theme }, language];
        if (App.StartsWithComputer is { } autostart)
        {
            var start = new ToggleSwitch { IsChecked = autostart.IsOn };
            start.IsCheckedChanged += (_, _) => _ = TryAsync(() => { autostart.Set(start.IsChecked == true); return Task.CompletedTask; });
            general.Add(MatFormFields.SwitchRow(T("Bei der Anmeldung starten", "Start at sign-in"), T("Nur so wird regelmäßig gesichert.", "Only then it backs up regularly."), start));
        }
        Add(SettingsTab.General, T("Allgemein", "General"), [.. general]);
        Add(SettingsTab.Connections, T("Verbindungen", "Connections"), _connections);

        _check = Ui.Button("refresh", T("Nach Updates suchen", "Check for updates"), () => _ = CheckAsync());
        _install = Ui.Button("download", T("Update installieren", "Install update"), () => _ = InstallAsync(), isPrimary: true);
        Add(SettingsTab.Updates, "Updates", [.. UpdateRows()]);
        Add(SettingsTab.Advanced, T("Erweitert", "Advanced"),
            new MatSettingRow { Title = T("Datenordner", "Data folder"), Description = window.Core.Paths.DataFolder, Content = Ui.Button("folder-open", T("Öffnen", "Open"), () => Ui.OpenExternal(window.Core.Paths.DataFolder)) },
            new MatSettingRow { Title = T("Problembericht", "Problem report"), Description = T("Schick das Protokoll mit, wenn du ein Problem meldest.", "Send the log along when you report a problem."), Content = Ui.Button("file-text", T("Log-Ordner öffnen", "Open log folder"), () => Ui.OpenExternal(window.Core.Paths.LogFolder)) });
        Frame.Body = _tabs;
    }

    private void Add(SettingsTab tab, string title, params Control[] rows)
    {
        if (rows[^1] is MatSettingRow last) last.BorderThickness = default;
        var column = new StackPanel();
        column.Children.AddRange(rows);
        _tabs.Items.Add(new TabItem { Tag = tab, Header = title, Content = MatPage.FormBody(column, 880) });
    }

    public void Choose(SettingsTab tab) => _tabs.SelectedItem = _tabs.Items.OfType<TabItem>().First(item => item.Tag is SettingsTab found && found == tab);

    public override void Refresh()
    {
        ShowUpdates();
        var settings = Window.Core.Settings.Read();
        var now = $"{settings.Server}|{settings.AccountName}|{Window.Core.IsConnected}|{Window.Backups.Jobs.Count}|{Window.Backups.OfServer?.Status.State == JobState.Disconnected}";
        if (now == _shown) return;
        _shown = now;
        ShowConnections();
    }

    // ---------------------------------------------------------------------------------------- connections

    private void ShowConnections()
    {
        var settings = Window.Core.Settings.Read();
        var isLost = Window.Backups.OfServer?.Status.State == JobState.Disconnected;
        void Connect() => Window.Go(MainWindow.Place.Connect);
        var server = !Window.Core.IsConnected
            ? new MatSettingRow { Title = T("MatBu-Server", "MatBu server"), Description = T("Nicht verbunden", "Not connected"), Content = Ui.Button("plug", T("Server verbinden", "Connect a server"), Connect, isPrimary: true) }
            : new MatSettingRow
            {
                Title = settings.Server, Description = isLost ? T("Die Verbindung wurde getrennt.", "The connection has ended.") : F("Angemeldet als {0}", "Signed in as {0}", settings.AccountName),
                Content = isLost ? new MatActionBar { Children = { Ui.Button("plug", T("Neu verbinden", "Connect again"), Connect, isPrimary: true), Ui.Button("x", T("Trennen", "Disconnect"), () => _ = DisconnectAsync()) } }
                    : Ui.Button("x", T("Trennen", "Disconnect"), () => _ = DisconnectAsync())
            };
        var local = Window.Backups.Jobs.Count(item => item.Job.IsLocal);
        var targets = new MatSettingRow
        {
            Title = T("Ordner, Laufwerke und NAS", "Folders, drives and NAS"), BorderThickness = default,
            Description = local switch { 0 => T("Noch kein Ziel", "No target yet"), 1 => T("1 Ziel", "1 target"), _ => F("{0} Ziele", "{0} targets", local) },
            Content = Ui.Button("database", T("Ziele verwalten", "Manage targets"), () => Window.Go(MainWindow.Place.Targets))
        };
        _connections.Children.Clear();
        _connections.Children.AddRange([server, targets]);
    }

    private Task DisconnectAsync() => TryAsync(async () =>
    {
        if (!await ConfirmDialog.AskAsync(Window, T("Computer trennen?", "Disconnect this computer?"),
                T("Auf dieses MatBu wird nicht mehr gesichert. Die vorhandenen Sicherungen bleiben dort.", "Nothing is backed up to this MatBu any more. The backups so far stay there."), T("Trennen", "Disconnect"), isDestructive: true)) return;
        // Also when the page is left meanwhile: half a disconnecting would leave the key behind.
        await Window.Backups.DisconnectAsync(default);
    });

    // ---------------------------------------------------------------------------------------- updates

    private IEnumerable<Control> UpdateRows()
    {
        var facts = new MatFacts { LabelWidth = 130, Facts = [new MatFact(T("Installiert", "Installed"), App.Version), new MatFact(T("Kanal", "Channel"), App.Channel switch { "release" => T("Release (stabil)", "Release (stable)"), "nightly" => T("Nightly (Vorschau)", "Nightly (preview)"), _ => T("Lokaler Build", "Local build") })] };
        _checked.Margin = new Thickness(0, 14, 0, 0);
        var buttons = new MatActionBar { Margin = new Thickness(0, 14, 0, 10) };
        yield return Ui.Card(facts);
        yield return _checked;
        yield return buttons;
        if (LauncherLink.IsManaged) buttons.Children.Add(Ui.Button("external", T("Im MatLauncher öffnen", "Open in MatLauncher"), () => LauncherLink.ShowInLauncher()));
        else if (Updater.CanUpdate) buttons.Children.AddRange([_install, _check]);
        buttons.Children.Add(Ui.Button("external", T("Versionen auf GitHub", "Versions on GitHub"), () => Ui.OpenExternal(AboutPage.Repository + "/releases")));
        if (!Updater.CanUpdate) yield break;
        var itself = new ToggleSwitch { IsChecked = Window.Core.Settings.Read().UpdatesItself };
        itself.IsCheckedChanged += (_, _) => Window.Core.Settings.Update(item => item with { UpdatesItself = itself.IsChecked == true });
        yield return MatFormFields.SwitchRow(T("Updates automatisch installieren", "Install updates automatically"), T("Nie während einer Sicherung und nur bei geschlossenem Fenster.", "Never during a backup and only while the window is closed."), itself, isLast: true);
    }

    internal static string UpdateWords(Updater? updater) => LauncherLink.IsManaged ? T("MatLauncher hält MatBu aktuell.", "MatLauncher keeps MatBu up to date.")
        : !Updater.CanUpdate ? MatVersion.LocalNote(App.Channel) ?? T("Diese Kopie ist nicht installiert. Lade neue Versionen von GitHub.", "This copy is not installed. Get new versions from GitHub.")
        : updater?.Found is { } found ? F("Version {0} ist verfügbar.", "Version {0} is available.", found.Version)
        : updater?.LastCheck is { } last ? F("MatBu ist aktuell. Zuletzt geprüft: {0}.", "MatBu is up to date. Last checked: {0}.", Ui.When(last))
        : T("Noch nicht geprüft.", "Not checked yet.");

    private void ShowUpdates()
    {
        if (_isInstalling) return;
        _checked.Text = UpdateWords(Window.Updater);
        _checked.IsVisible = _checked.Text.Length > 0;
        _install.IsVisible = Window.Updater?.Found is not null;
    }

    private Task CheckAsync() => TryAsync(async () =>
    {
        if (Window.Updater is not { } updater) return;
        _check.IsEnabled = false;
        try { await updater.CheckAsync(); }
        catch (HttpRequestException) { Frame.Message.Show(T("Das Internet ist gerade nicht erreichbar.", "The internet cannot be reached right now."), MatInfoSeverity.Error); }
        finally { _check.IsEnabled = true; }
        ShowUpdates();
    });

    private Task InstallAsync() => TryAsync(async () =>
    {
        if (Window.Updater is not { } updater || _isInstalling) return;
        _isInstalling = true;
        _checked.Text = T("Wird geladen, danach startet MatBu neu …", "Loading, then MatBu starts again …");
        _install.IsEnabled = _check.IsEnabled = false;
        try { await updater.InstallAsync(withWindow: true); }
        catch (HttpRequestException) { Frame.Message.Show(T("Das Internet ist gerade nicht erreichbar.", "The internet cannot be reached right now."), MatInfoSeverity.Error); }
        finally
        {
            _isInstalling = false;
            _install.IsEnabled = _check.IsEnabled = true;
            ShowUpdates();
        }
    });
}
