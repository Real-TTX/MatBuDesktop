using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Pages;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>The window: choose where to and what, then the pages. Closing it leaves MatBu next to the clock.</summary>
internal sealed class MainWindow : MatWindow
{
    public enum Place { Overview, Restore, History, Settings, Target, Connect, Job }

    private readonly MatNav _nav = new() { AppName = App.ProductName, Version = App.ShortVersion, Channel = App.Channel };
    private readonly Dictionary<Place, MatNavItem> _items;
    private readonly ScrollViewer _host = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly MatIcon _stateIcon = Ui.Glyph("check", size: 16);
    private readonly TextBlock _stateText = Ui.Text("", wraps: false);
    private readonly TextBlock _account = Ui.Text("", "MatText.Faint", wraps: false);
    private Place _place = Place.Overview;
    private Page? _page;

    public MainWindow(MatBuApp core, Backups backups)
    {
        (Core, Backups) = (core, backups);
        (Title, Width, Height, MinWidth, MinHeight) = (App.ProductName, 1060, 720, 780, 520);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseOwnTitleBar();
        _host.Use(BackgroundProperty, "Mat.Surface");
        _account.Margin = new Thickness(10, 0, 0, 4);

        _stateText.FontWeight = FontWeight.SemiBold;
        _stateText.VerticalAlignment = VerticalAlignment.Center;
        var bar = new MatTitleBar
        {
            AppName = App.ProductName, Logo = Ui.Logo, WordMark = Ui.WordMark(),
            Center = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Children = { _stateIcon, _stateText } }
        };

        _items = new()
        {
            [Place.Overview] = new MatNavItem("dashboard", T("Übersicht", "Overview")),
            [Place.Restore] = new MatNavItem("restore", T("Wiederherstellen", "Restore")),
            [Place.History] = new MatNavItem("clock", T("Verlauf", "History")),
            [Place.Settings] = new MatNavItem("settings", T("Einstellungen", "Settings"))
        };
        _nav.Items.AddRange([_items[Place.Overview], _items[Place.Restore], _items[Place.History]]);
        _nav.Settings = _items[Place.Settings];
        _nav.TitleBar = bar;
        _nav.Foot = _account;
        _nav.ItemInvoked += (_, item) => Go(_items.First(pair => pair.Value == item).Key);
        _nav.AboutRequested += (_, _) => ShowInfo();
        _nav.FoldChanged += (_, folded) => _nav.IsFolded = folded;

        Grid.SetColumn(_host, 1);
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Children = { _nav, _host } };
        Grid.SetRow(body, 1);
        Content = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), Children = { bar, body } };

        Backups.Changed += OnChanged;
        Closed += (_, _) =>
        {
            Backups.Changed -= OnChanged;
            _page?.Leave();
        };
        Go(Place.Overview);
        _ = Backups.RefreshAsync(default);
    }

    public MatBuApp Core { get; }
    public Backups Backups { get; }
    public Page? Current => _page;

    /// <param name="with">What the page is about: the job to set up, or where to restore from.</param>
    public void Go(Place place, BackupJob? with = null)
    {
        // Without a job the overview is the first step: where to.
        if (place == Place.Overview && Backups.Jobs.Count == 0) place = Place.Target;
        if (place != _place || with is not null || _page is null)
        {
            _place = place;
            _page?.Leave();
            _host.Content = _page = place switch
            {
                Place.Target => new TargetPage(this),
                Place.Connect => new ConnectPage(this),
                Place.Job => new JobPage(this, with ?? new BackupJob()),
                Place.Restore => new RestorePage(this, with),
                Place.History => new HistoryPage(this),
                Place.Settings => new SettingsPage(this),
                _ => new OverviewPage(this)
            };
            _host.Offset = default;
        }
        Refresh();
    }

    /// <summary>Restores what another computer, or this one in earlier days, has put into a folder.</summary>
    internal void RestoreFrom(string folder)
    {
        var target = FolderPlace.TargetOf(folder);
        Go(Place.Restore, new BackupJob { Target = target, Name = Backups.NameOf(target) });
    }

    public void ShowInfo()
    {
        var settings = Core.Settings.Read();
        var status = Backups.Overall;
        new MatInfoWindow(new MatInfo(App.ProductName, App.Version, App.Channel, MatState.Custom(StatusText.Of(status).Title, "--mat-" + StatusText.Of(status).Color, MatStateMark.None),
            T("MatBu Desktop sichert die Ordner dieses Computers auf ein MatBu, ein Laufwerk oder NAS.", "MatBu Desktop backs up the folders of this computer to a MatBu, a drive or NAS."),
            [new MatFact(T("Server", "Server"), settings.Server.Length > 0 ? settings.Server : "–"), new MatFact(T("Datenordner", "Data folder"), Core.Paths.DataFolder, IsMono: true)])
        { Logo = Ui.Logo, OpenLogFolder = () => Ui.OpenExternal(Core.Paths.LogFolder) }).Show(this);
    }

    private void OnChanged() => Ui.Post(Refresh);

    internal void Refresh()
    {
        var text = StatusText.Of(Backups.Overall);
        _stateIcon.Icon = text.Icon;
        _stateIcon.Use(MatIcon.ForegroundProperty, MatTheme.KeyOf("--mat-" + text.Color));
        _stateText.Text = text.Title;
        AutomationProperties.SetName(_stateText, text.Title);
        _account.Text = Core.Settings.Read().AccountName;
        _nav.Select(_items.GetValueOrDefault(_place, _items[Place.Overview]));
        _page?.Refresh();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _nav.ApplyWindowWidth(e.NewSize.Width);
    }
}
