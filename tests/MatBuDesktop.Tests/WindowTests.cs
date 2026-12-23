using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Pages;
using Xunit;

namespace MatBuDesktop.Tests;

/// <summary>The whole way through the window against a real MatBu, without a screen. MATBU_SHOTS = a folder for pictures of every page.</summary>
public sealed class WindowTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    [Theory]
    [InlineData("de"), InlineData("en")]
    public async Task Connect_choose_back_up_and_restore(string language)
    {
        using var server = new TestServer();
        server.Write("Dokumente/Rechnungen/Strom Dezember.pdf", 96_000);
        server.Write("Dokumente/Mietvertrag.pdf", 1_900_000);
        server.Write("Bilder/IMG_4711.jpg", 4_200_000);
        using var session = HeadlessUnitTestSession.StartNew(typeof(WindowTests));
        // With a result, or nobody waits for the end of it.
        Assert.True(await session.Dispatch(async () =>
        {
            App.UseLanguage(language);
            FoldersPage.Known = () => [];
            using var core = server.Start();
            await using var backup = new ComputerBackup(core, isAutomatic: false);
            var window = new MainWindow(core, backup);
            window.Show();
            await Shot("1-connect");
            if (OperatingSystem.IsWindows())
            {
                var setup = Setup.SetupWindow.Create(MatDesktop.MatSetupMode.Setup, @"C:\Users\Anna\AppData\Local\Programs\MatBu", null, _ => Task.CompletedTask);
                setup.Show();
                await Shot("0-setup", setup);
                setup.GoTo(MatDesktop.MatSetupStepKind.Options);
                Assert.Equal(["autostart", "shortcut"], setup.OptionValues.Where(item => item.Value).Select(item => item.Key).Order());
                await Shot("0-setup-options", setup);
                setup.Close();
            }
            var connect = Assert.IsType<ConnectPage>(window.Current);
            var asked = new TaskCompletionSource<string>();
            ConnectPage.OpenBrowser = asked.SetResult;
            connect.Address = "http://localhost";
            connect.Connect();
            var address = await asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await Shot("2-code");
            server.Confirm(address[(address.LastIndexOf('=') + 1)..]);

            await Until(() => window.Current is FoldersPage);
            var folders = (FoldersPage)window.Current!;
            folders.Add(server.Folder("Dokumente"), true);
            folders.Add(server.Folder("Bilder"), true);
            await Shot("3-folders");
            Assert.Equal(2, Boxes(window).Count());
            folders.Begin();
            await Until(() => window.Current is OverviewPage && backup.Status is { State: ComputerState.Ready, LastBackup: not null });
            await Shot("4-overview");

            window.Go(MainWindow.Place.Restore);
            var restore = Assert.IsType<RestorePage>(window.Current);
            await Until(() => Texts(window).Contains("Dokumente"));
            await Shot("5-restore");
            restore.Choose(ComputerPaths.ToBackup(server.Folder("Dokumente")));
            await restore.RestoreAsync(server.Folder("zurück"));
            await Shot("6-restored");
            var back = Assert.Single(Directory.GetFiles(server.Folder("zurück"), "Mietvertrag.pdf", SearchOption.AllDirectories));
            Assert.Equal(File.ReadAllBytes(Path.Combine(server.Folder("Dokumente"), "Mietvertrag.pdf")), File.ReadAllBytes(back));
            Assert.Empty(Directory.GetFiles(server.Folder("zurück"), "IMG_4711.jpg", SearchOption.AllDirectories));

            window.Go(MainWindow.Place.History);
            await Shot("7-history");
            window.Go(MainWindow.Place.Settings);
            await Shot("8-settings");
            window.Go(MainWindow.Place.Folders);
            await Shot("9-folders");
            await backup.PauseAsync();
            window.Go(MainWindow.Place.Overview);
            await Shot("10-paused");
            Assert.Equal(ComputerState.Paused, backup.Status.State);
            server.DisconnectAll();
            await backup.RefreshAsync(default);
            await Until(() => window.Current is ConnectPage);
            await Shot("11-disconnected");
            window.Close();
            return true;

            async Task Shot(string name, Window? other = null)
            {
                for (var round = 0; round < 25; round++)
                {
                    await Task.Delay(20);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                using var frame = (other ?? window).CaptureRenderedFrame();
                Assert.NotNull(frame);
                if (Environment.GetEnvironmentVariable("MATBU_SHOTS") is { Length: > 0 } folder) frame.Save(Path.Combine(Directory.CreateDirectory(folder).FullName, $"{language}-{name}.png"));
            }
        }, CancellationToken.None));
    }

    private static IEnumerable<CheckBox> Boxes(Window window) => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<CheckBox>();
    private static List<string?> Texts(Window window) => [.. Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<TextBlock>().Select(item => item.Text)];

    private static async Task Until(Func<bool> isSo)
    {
        for (var round = 0; round < 400 && !isSo(); round++)
        {
            await Task.Delay(50);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        Assert.True(isSo());
    }
}
