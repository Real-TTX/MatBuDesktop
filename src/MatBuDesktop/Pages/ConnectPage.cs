using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MatBuDesktop.Core.Business;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>The address, then the browser. The code stands in both, so nobody confirms somebody else's computer.</summary>
internal sealed class ConnectPage : Page
{
    private readonly TextBox _address = new() { Watermark = "https://" };
    private readonly Button _connect;
    private readonly StackPanel _start = new() { Orientation = Orientation.Horizontal, Spacing = 10 };
    private readonly StackPanel _waiting = new() { Spacing = 10, IsVisible = false };
    private readonly TextBlock _code = Ui.Text("");
    private CancellationTokenSource? _attempt;
    private string _page = "";

    public ConnectPage(MainWindow window) : base(window, T("Mit deinem MatBu verbinden", "Connect to your MatBu"), T("Die Adresse bekommst du von deinem Admin.", "Your admin gives you the address."))
    {
        Body.MaxWidth = 460;
        Body.Margin = new Thickness(28, 70, 28, 24);
        Body.Children.Insert(0, new Image { Source = Ui.Logo, Width = 72, Height = 72, HorizontalAlignment = HorizontalAlignment.Left });
        _address.Text = window.Core.Settings.Read().Server;
        _address.KeyDown += (_, pressed) => { if (pressed.Key == Key.Enter) Connect(); };
        _connect = Ui.Button("login", T("Anmelden im Browser", "Sign in with the browser"), Connect, isPrimary: true);
        _code.Use(TextBlock.FontSizeProperty, "Mat.FontSize2xl");
        _code.FontFamily = MatTheme.MonoFont();
        _waiting.Children.Add(Ui.Text(T("Bestätige diesen Computer im Browser. Dort steht derselbe Code:", "Confirm this computer in the browser. It shows the same code:")));
        _waiting.Children.Add(_code);
        _waiting.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { Ui.Button("external", T("Browser noch einmal öffnen", "Open the browser again"), () => Ui.OpenExternal(_page)), Ui.Button("x", T("Abbrechen", "Cancel"), () => _attempt?.Cancel()) }
        });
        Body.Children.Add(new MatFormField { Label = T("Server", "Server"), Content = _address });
        _start.Children.AddRange([_connect, Ui.Button("back", T("Zurück", "Back"), () => window.Go(MainWindow.Place.Overview))]);
        Body.Children.Add(_start);
        Body.Children.Add(_waiting);
    }

    /// <summary>The tests press "Confirm" themselves.</summary>
    internal static Action<string> OpenBrowser { get; set; } = Ui.OpenExternal;

    internal string Address { set => _address.Text = value; }

    internal async void Connect()
    {
        if (_attempt is not null) return;
        using var attempt = _attempt = CancellationTokenSource.CreateLinkedTokenSource(Left);
        _connect.IsEnabled = _address.IsEnabled = false;
        var isConnected = false;
        await TryAsync(async () =>
        {
            await Window.Backups.ConnectAsync(_address.Text ?? "", start =>
        {
            Ui.Post(() =>
            {
                (_page, _code.Text) = (start.VerificationUrl, start.UserCode);
                (_waiting.IsVisible, _start.IsVisible) = (true, false);
                OpenBrowser(start.VerificationUrl);
            });
            return Task.CompletedTask;
            }, attempt.Token);
            isConnected = true;
        });
        _attempt = null;
        if (isConnected)
        {
            Window.Go(Window.Backups.OfServer is null ? MainWindow.Place.Job : MainWindow.Place.Overview);
            return;
        }
        (_waiting.IsVisible, _start.IsVisible, _connect.IsEnabled, _address.IsEnabled) = (false, true, true, true);
    }

    public override void Leave()
    {
        base.Leave();
        _attempt?.Cancel();
    }
}
