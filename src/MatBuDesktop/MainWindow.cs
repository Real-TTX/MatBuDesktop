using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using MatBu.Services.Repository;
using MatBuDesktop.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Pages;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>The menu and one page beside it. Closing it leaves MatBu next to the clock.</summary>
internal sealed class MainWindow : MatWindow
{
    public enum Place { Overview, Restore, History, Targets, Settings, About, Target, Connect, Job, Key }

    private static readonly Size Default = new(1180, 780);
    private readonly MatNav _nav = new() { AppName = App.ProductName, Version = App.ShortVersion, Channel = App.Channel };
    private readonly Dictionary<Place, MatNavItem> _items;
    private readonly ContentControl _host = new() { HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch, VerticalContentAlignment = Avalonia.Layout.VerticalAlignment.Stretch };
    private readonly TargetChooser _chooser;
    private readonly TargetLine _folders, _server;
    private Place _place = Place.Overview;
    private Page? _page;

    public MainWindow(MatBuApp core, Backups backups, Updater? updater = null)
    {
        (Core, Backups, Updater) = (core, backups, updater);
        (Title, MinWidth, MinHeight) = (App.ProductName, 860, 560);
        var saved = core.Settings.Read();
        RestorePlacement(saved.Window is { } at ? new MatWindowPlacement(at.X, at.Y, at.Width, at.Height, MatWindowPlacement.ParseMode(at.Mode)) : new MatWindowPlacement(null, null, Default.Width, Default.Height), Default);
        PlacementChanged += (_, now) => core.Settings.Update(settings => settings with { Window = new WindowPlace(now.X, now.Y, now.Width, now.Height, now.Mode.ToString()) });
        UseOwnTitleBar();

        var command = OperatingSystem.IsMacOS() ? "⌘" : T("Strg+", "Ctrl+");
        _items = new()
        {
            [Place.Overview] = new MatNavItem("dashboard", T("Übersicht", "Overview"), command + "1"),
            [Place.Restore] = new MatNavItem("restore", T("Wiederherstellen", "Restore"), command + "2"),
            [Place.History] = new MatNavItem("clock", T("Verlauf", "History"), command + "3"),
            [Place.Targets] = new MatNavItem("database", T("Ziele", "Targets"), command + "4"),
            [Place.Settings] = new MatNavItem("settings", T("Einstellungen", "Settings"), command + ",")
        };
        _chooser = new TargetChooser(TargetMenu);
        _folders = new TargetLine(() => Go(Backups.Jobs.Any(item => item.Job.IsLocal) ? Place.Targets : Place.Target));
        _server = new TargetLine(OpenServer);
        var bar = new MatTitleBar { AppName = App.ProductName, Logo = Ui.Logo, WordMark = Ui.WordMark(), Center = _chooser };
        _nav.Items.AddRange([_items[Place.Overview], _items[Place.Restore], _items[Place.History], _items[Place.Targets]]);
        _nav.Settings = _items[Place.Settings];
        _nav.TitleBar = bar;
        _nav.FoldShortcut = command + "B";
        _nav.Foot = new StackPanel { Spacing = 2, Margin = new Thickness(0, 10, 0, 8), Children = { _folders, _server } };
        _nav.ItemInvoked += (_, item) => Go(_items.First(pair => pair.Value == item).Key);
        _nav.AboutRequested += (_, _) => Go(Place.About);
        _nav.UpdateRequested += (_, _) => ShowSettings(SettingsTab.Updates);
        _nav.IsFolded = _folders.IsFolded = _server.IsFolded = saved.IsMenuFolded;
        _nav.FoldChanged += (_, isFolded) =>
        {
            _folders.IsFolded = _server.IsFolded = isFolded;
            core.Settings.Update(settings => settings with { IsMenuFolded = isFolded });
        };

        Grid.SetColumn(_host, 1);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { _nav, _host } };
        Grid.SetRow(body, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { bar, body } };

        Backups.Changed += OnChanged;
        if (updater is not null) updater.Changed += OnChanged;
        Closed += (_, _) =>
        {
            Backups.Changed -= OnChanged;
            if (updater is not null) updater.Changed -= OnChanged;
            _page?.Leave();
        };
        Go(Place.Overview);
        _ = Backups.RefreshAsync(default);
    }

    public MatBuApp Core { get; }
    public Backups Backups { get; }
    /// <summary>null in a test.</summary>
    public Updater? Updater { get; }
    public Page? Current => _page;
    /// <summary>For tests: what stands at the foot of the menu.</summary>
    internal IReadOnlyList<string> FootWords => [_folders.Words, _server.Words];

    /// <param name="with">What the page is about: the job to set up, or where to restore from.</param>
    public void Go(Place place, BackupJob? with = null)
    {
        // Without a job the overview is the first step: where to.
        if (place == Place.Overview && Backups.Jobs.Count == 0) place = Place.Target;
        if (place == _place && with is null && _page is not null) Refresh();
        else if (place == Place.Key && with is not null && Core.Keys.IsLocked(with.KeyId)) _ = OpenKeyAsync(with);
        else
        {
            Show(place, place switch
            {
                Place.Target => new TargetPage(this),
                Place.Connect => new ConnectPage(this),
                Place.Job => new JobPage(this, with ?? new BackupJob()),
                Place.Key when with is not null => KeyPageOf(with),
                Place.Restore => new RestorePage(this, with),
                Place.History => new HistoryPage(this),
                Place.Targets => new TargetsPage(this),
                Place.Settings => new SettingsPage(this),
                Place.About => new AboutPage(this),
                _ => new OverviewPage(this)
            });
        }
    }

    private Page KeyPageOf(BackupJob job) => Core.Keys.Find(job.KeyId) is { } key ? new KeyPage(this, job, key) : new UnlockPage(this, job);

    /// <summary>The desktop asks for the password of its keyring first, and the window goes on meanwhile. Whoever does not know it can still enter the recovery key.</summary>
    private async Task OpenKeyAsync(BackupJob job)
    {
        await Core.Keys.UnlockAsync(job.KeyId);
        Show(Place.Key, KeyPageOf(job));
    }

    /// <summary>A page that is about more than a job.</summary>
    internal void Show(Place place, Page page)
    {
        _page?.Leave();
        (_place, _host.Content, _page) = (place, page, page);
        Refresh();
    }

    /// <summary>The key of the target that is being added. Whoever goes back and forth sees the same one, or the file they have saved would be of no use.</summary>
    internal RepositoryKey? NewKey { get; set; }

    /// <summary>From a new target on to its folders; when it is to be encrypted and has no key yet, there first.</summary>
    /// <param name="keyId">The key of what is there already.</param>
    internal void SetUp(BackupJob job, string keyId, bool isEncrypted)
    {
        if (isEncrypted && keyId.Length == 0) Show(Place.Key, new KeyPage(this, job, NewKey ??= RepositoryKey.Create(), isNew: true));
        else Go(Place.Job, job with { KeyId = keyId });
    }

    public void ShowSettings(SettingsTab tab)
    {
        Go(Place.Settings);
        (_page as SettingsPage)?.Choose(tab);
    }

    /// <summary>Restores what another computer, or this one in earlier days, has put into a folder.</summary>
    internal void RestoreFrom(string folder)
    {
        var target = FolderPlace.TargetOf(folder);
        Go(Place.Restore, new BackupJob { Target = target, Name = Backups.NameOf(target) });
    }

    /// <summary>To what is missing for a backup to the MatBu server, else to the list.</summary>
    private void OpenServer()
    {
        if (!Core.IsConnected || Backups.OfServer?.Status.State == JobState.Disconnected) Go(Place.Connect);
        else if (Backups.OfServer is null) Go(Place.Job, new BackupJob());
        else Go(Place.Targets);
    }

    private IEnumerable<Control> TargetMenu()
    {
        foreach (var job in Backups.Jobs)
        {
            var saved = job.Job;
            yield return Ui.MenuItem(Ui.IconOf(saved.Kind), $"{saved.Name} · {StatusText.Of(job.Status).Title}", () =>
            {
                Go(Place.Targets);
                (_page as TargetsPage)?.Choose(saved.Id);
            });
        }
        if (Backups.Jobs.Count > 0) yield return new Separator();
        yield return Ui.MenuItem("database", T("Ziele verwalten …", "Manage targets …"), () => Go(Place.Targets));
        yield return Ui.MenuItem("plus", T("Neues Ziel …", "New target …"), () => Go(Place.Target));
    }

    private void OnChanged() => Ui.Post(Refresh);

    internal void Refresh()
    {
        ShowTargets();
        _nav.UpdateVersion = Updater?.Found?.Version;
        _nav.Select(_place switch
        {
            Place.About => null,
            Place.Target when Backups.Jobs.Count == 0 => _items[Place.Overview],
            Place.Target or Place.Connect or Place.Job or Place.Key => _items[Place.Targets],
            _ => _items[_place]
        });
        _page?.Refresh();
    }

    private void ShowTargets()
    {
        var overall = StatusText.Of(Backups.Overall);
        _chooser.Show(new TargetState("", overall.Title, Backups.Overall is null ? null : overall.Key, overall.Detail));

        var folders = Backups.Jobs.Where(item => item.Job.IsLocal).Select(item => item.Status).ToList();
        _folders.Show(folders switch
        {
            [] => new TargetState("hard-drive", T("Ordner oder NAS wählen", "Choose a folder or NAS"), null, T("Auf ein Laufwerk oder NAS sichern", "Back up to a drive or NAS")),
            [var one] => new TargetState(Ui.IconOf(one.Job.Kind), one.Job.Name, StatusText.Of(one).Key, $"{one.Job.Target}\n{StatusText.Of(one).Title}"),
            _ => new TargetState("hard-drive", F("{0} Ordner und Laufwerke", "{0} folders and drives", folders.Count), StatusText.Of(folders.MinBy(item => item.State)).Key,
                string.Join('\n', folders.Select(item => $"{item.Job.Name}: {StatusText.Of(item).Title}")))
        });

        var settings = Core.Settings.Read();
        var host = Uri.TryCreate(settings.Server, UriKind.Absolute, out var address) ? address.Authority : settings.Server;
        var account = T("Angemeldet als ", "Signed in as ") + settings.AccountName;
        _server.Show(Backups.OfServer?.Status is { } server
            ? new TargetState("server", host.Length > 0 ? host : T("MatBu nicht verbunden", "MatBu not connected"), StatusText.Of(server).Key, StatusText.Of(server).Title + (host.Length > 0 ? "\n" + account : ""))
            : Core.IsConnected ? new TargetState("server", host, "Mat.Success", account)
            : new TargetState("server", T("Mit MatBu verbinden", "Connect to MatBu"), null, T("Auf einen MatBu-Server sichern", "Back up to a MatBu server")));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.KeyModifiers != (OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control)) return;
        Place? place = e.Key switch { Key.D1 => Place.Overview, Key.D2 => Place.Restore, Key.D3 => Place.History, Key.D4 => Place.Targets, Key.OemComma => Place.Settings, _ => null };
        if (place is { } to) Go(to);
        else if (e.Key == Key.B) _nav.IsFolded = !_nav.IsFolded;
        else return;
        e.Handled = true;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _nav.ApplyWindowWidth(e.NewSize.Width);
    }
}
