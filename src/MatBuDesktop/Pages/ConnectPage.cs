using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using MatBuDesktop.Core.Models;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>The address, then the browser. The code stands in both, so nobody confirms somebody else's computer.</summary>
internal sealed class ConnectPage : Page
{
    private readonly TextBox _address = new() { Watermark = "https://" };
    private readonly Button _connect;
    private readonly MatFormField _field;
    private readonly MatActionBar _start;
    private readonly Border _waiting;
    private readonly SelectableTextBlock _code = new() { FontFamily = MatTheme.MonoFont(), FontWeight = Avalonia.Media.FontWeight.SemiBold, LetterSpacing = 3 };
    private CancellationTokenSource? _attempt;
    private string _page = "";

    public ConnectPage(MainWindow window) : base(window, T("Mit MatBu verbinden", "Connect to MatBu"), T("Sichere auf einen MatBu-Server.", "Back up to a MatBu server."))
    {
        _address.Text = window.Core.Settings.Read().Server;
        _address.KeyDown += (_, pressed) => { if (pressed.Key == Key.Enter) Connect(); };
        _field = new MatFormField { Label = T("Adresse des Servers", "Address of the server"), Hint = T("Die Adresse bekommst du von deinem Admin.", "Your admin gives you the address."), Content = _address };
        _code.Use(TextBlock.FontSizeProperty, "Mat.FontSize3xl");
        _code.Use(TextBlock.ForegroundProperty, "Mat.AccentText");
        _waiting = Ui.Card(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Ui.Text(T("Dein Code", "Your code"), "MatText.Muted"), _code, Ui.Text(T("Bestätige diesen Computer im Browser. Dort steht derselbe Code.", "Confirm this computer in the browser. It shows the same code.")),
                new MatActionBar { Children = { Ui.Button("external", T("Browser noch einmal öffnen", "Open the browser again"), () => Ui.OpenExternal(_page)), Ui.Button("x", T("Abbrechen", "Cancel"), () => _attempt?.Cancel()) } }
            }
        });
        _waiting.IsVisible = false;
        _connect = Ui.Button("globe", T("Im Browser anmelden", "Sign in with the browser"), Connect, isPrimary: true);
        _start = new MatActionBar { Children = { _connect, Ui.Button("back", T("Zurück", "Back"), () => window.Go(window.Backups.Jobs.Count == 0 ? MainWindow.Place.Overview : MainWindow.Place.Targets)) } };
        Frame.Body = MatPage.FormBody(new StackPanel { Spacing = 14, Children = { _field, _waiting } }, 560);
        Frame.SetFooter(_start);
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
                    if (_attempt != attempt) return;
                    (_page, _code.Text) = (start.VerificationUrl, start.UserCode);
                    (_waiting.IsVisible, _field.IsVisible, _start.IsVisible) = (true, false, false);
                    OpenBrowser(start.VerificationUrl);
                });
                return Task.CompletedTask;
            }, attempt.Token);
            isConnected = true;
        });
        _attempt = null;
        // Who has gone to another page meanwhile stays there.
        if (isConnected && Window.Current == this)
        {
            if (Window.Backups.OfServer is null) Window.Go(MainWindow.Place.Job, new BackupJob());
            else Window.Go(MainWindow.Place.Overview);
            return;
        }
        (_waiting.IsVisible, _field.IsVisible, _start.IsVisible, _connect.IsEnabled, _address.IsEnabled) = (false, true, true, true, true);
    }

    public override void Leave()
    {
        base.Leave();
        _attempt?.Cancel();
    }
}
