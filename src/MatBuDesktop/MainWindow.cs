using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Pages;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>The window: connect, then choose folders, then the pages. Closing it leaves MatBu next to the clock.</summary>
internal sealed class MainWindow : MatWindow
{
    public enum Place { Overview, Folders, Restore, History, Settings }

    private readonly MatNav _nav = new() { AppName = App.ProductName, Version = App.Version };
    private readonly Dictionary<Place, MatNavItem> _items;
    private readonly ScrollViewer _host = new() { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    private readonly MatIcon _stateIcon = Ui.Glyph("check", size: 16);
    private readonly TextBlock _stateText = Ui.Text("", wraps: false);
    private readonly TextBlock _account = Ui.Text("", "MatText.Faint", wraps: false);
    private Place _place = Place.Overview;
    private Page? _page;

    public MainWindow(MatBuApp core, ComputerBackup backup)
    {
        (Core, Backup) = (core, backup);
        (Title, Width, Height, MinWidth, MinHeight) = (App.ProductName, 1060, 720, 780, 520);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        UseOwnTitleBar();

        var wordMark = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold }.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXl");
        wordMark.Inlines!.Add(new Run("Mat"));
        var second = new Run("Bu");
        second.Bind(TextElement.ForegroundProperty, this.GetResourceObservable("Mat.AccentText"));
        wordMark.Inlines.Add(second);
        _stateText.FontWeight = FontWeight.SemiBold;
        _stateText.VerticalAlignment = VerticalAlignment.Center;
        var bar = new MatTitleBar
        {
            AppName = App.ProductName, Logo = Ui.Logo, WordMark = wordMark,
            Center = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, Children = { _stateIcon, _stateText } }
        };

        _items = new()
        {
            [Place.Overview] = new MatNavItem("dashboard", T("Übersicht", "Overview")),
            [Place.Folders] = new MatNavItem("folder", T("Ordner", "Folders")),
            [Place.Restore] = new MatNavItem("restore", T("Wiederherstellen", "Restore")),
            [Place.History] = new MatNavItem("clock", T("Verlauf", "History")),
            [Place.Settings] = new MatNavItem("settings", T("Einstellungen", "Settings"))
        };
        _nav.Items.AddRange([_items[Place.Overview], _items[Place.Folders], _items[Place.Restore], _items[Place.History]]);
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

        Backup.Changed += OnChanged;
        Closed += (_, _) =>
        {
            Backup.Changed -= OnChanged;
            _page?.Leave();
        };
        Refresh();
        _ = Backup.RefreshAsync(default);
    }

    public MatBuApp Core { get; }
    public ComputerBackup Backup { get; }
    public Page? Current => _page;

    public void Go(Place place)
    {
        (_place, var old) = (place, _place);
        if (old != place || _page is null) Open(null);
        Refresh();
    }

    public void ShowInfo()
    {
        var settings = Core.Settings.Read();
        var status = Backup.Status;
        new MatInfoWindow(new MatInfo(App.ProductName, App.Version, MatVersion.Release, MatState.Custom(StatusText.Of(status).Title, "--mat-" + StatusText.Of(status).Color, MatStateMark.None),
            T("MatBu Desktop sichert die Ordner dieses Computers auf dein MatBu.", "MatBu Desktop backs up the folders of this computer to your MatBu."),
            [new MatFact(T("Server", "Server"), settings.Server.Length > 0 ? settings.Server : "–"), new MatFact(T("Datenordner", "Data folder"), Core.Paths.DataFolder, IsMono: true)])
        { Logo = Ui.Logo, OpenLogFolder = () => Ui.OpenExternal(Core.Paths.LogFolder) }).Show(this);
    }

    private void OnChanged() => Ui.Post(Refresh);

    /// <summary>A computer that is not connected or has no folders yet sees only the next step.</summary>
    internal void Refresh()
    {
        var status = Backup.Status;
        var wanted = status.State is ComputerState.NotConnected or ComputerState.Disconnected ? typeof(ConnectPage)
            : status.State == ComputerState.NoFolders && _place != Place.Settings ? typeof(FoldersPage)
            : _place switch { Place.Folders => typeof(FoldersPage), Place.Restore => typeof(RestorePage), Place.History => typeof(HistoryPage), Place.Settings => typeof(SettingsPage), _ => typeof(OverviewPage) };
        if (_page?.GetType() != wanted) Open((Page)Activator.CreateInstance(wanted, this)!);

        var text = StatusText.Of(status);
        _stateIcon.Icon = text.Icon;
        _stateIcon.Use(MatIcon.ForegroundProperty, MatTheme.KeyOf("--mat-" + text.Color));
        _stateText.Text = text.Title;
        AutomationProperties.SetName(_stateText, text.Title);
        _account.Text = Core.Settings.Read().AccountName;
        _nav.IsVisible = wanted != typeof(ConnectPage) && status.State != ComputerState.NoFolders;
        _nav.Select(_items[wanted == typeof(FoldersPage) ? Place.Folders : _place]);
        _page!.Show(status);
    }

    private void Open(Page? page)
    {
        _page?.Leave();
        _page = page;
        _host.Content = page;
        _host.Offset = default;
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        _nav.ApplyWindowWidth(e.NewSize.Width);
    }
}
