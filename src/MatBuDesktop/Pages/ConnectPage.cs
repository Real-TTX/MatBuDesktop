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
        _connect.HorizontalAlignment = HorizontalAlignment.Left;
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
        Body.Children.Add(_connect);
        Body.Children.Add(_waiting);
    }

    /// <summary>The tests press "Confirm" themselves.</summary>
    internal static Action<string> OpenBrowser { get; set; } = Ui.OpenExternal;

    internal string Address { set => _address.Text = value; }

    public override void Show(ComputerStatus status)
    {
        if (status.State != ComputerState.Disconnected) return;
        var text = StatusText.Of(status);
        SetTitle(text.Title, text.Detail);
    }

    internal async void Connect()
    {
        if (_attempt is not null) return;
        using var attempt = _attempt = CancellationTokenSource.CreateLinkedTokenSource(Left);
        _connect.IsEnabled = _address.IsEnabled = false;
        await TryAsync(() => Window.Backup.ConnectAsync(_address.Text ?? "", start =>
        {
            Ui.Post(() =>
            {
                (_page, _code.Text) = (start.VerificationUrl, start.UserCode);
                (_waiting.IsVisible, _connect.IsVisible) = (true, false);
                OpenBrowser(start.VerificationUrl);
            });
            return Task.CompletedTask;
        }, attempt.Token));
        _attempt = null;
        (_waiting.IsVisible, _connect.IsVisible, _connect.IsEnabled, _address.IsEnabled) = (false, true, true, true);
    }

    public override void Leave()
    {
        base.Leave();
        _attempt?.Cancel();
    }
}
