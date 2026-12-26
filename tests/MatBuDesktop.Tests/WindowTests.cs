using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Pages;
using Xunit;

namespace MatBuDesktop.Tests;

/// <summary>The whole way through the window against a real MatBu, without a screen. MATBU_SHOTS = a folder for pictures of every page; scripts/shots.ps1 takes the ones of the README.</summary>
public sealed class WindowTests
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    [Theory]
    [InlineData("de"), InlineData("en")]
    public async Task Connect_choose_back_up_and_restore(string language)
    {
        // The pictures are taken in one language: both would use the same place.
        if (Environment.GetEnvironmentVariable("MATBU_SHOTS_DATA") is { Length: > 0 } && language != "de") return;
        using var server = new TestServer();
        server.Write("Dokumente/Rechnungen/Strom Dezember.pdf", 96_000);
        server.Write("Dokumente/Mietvertrag.pdf", 1_900_000);
        server.Write("Bilder/IMG_4711.jpg", 4_200_000);
        using var session = HeadlessUnitTestSession.StartNew(typeof(WindowTests));
        // With a result, or nobody waits for the end of it.
        Assert.True(await session.Dispatch(async () =>
        {
            App.UseLanguage(language);
            if (Environment.GetEnvironmentVariable("MATBU_SHOTS_THEME") == "dark") Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            JobPage.Known = () => [];
            using var core = server.Start();
            await using var backups = new Backups(core, isAutomatic: false);
            var window = new MainWindow(core, backups);
            window.Show();
            Assert.IsType<TargetPage>(window.Current);
            await Shot("0-target");
            // Where to back up to stands at the foot of the menu, as the libraries do in the other programs.
            Assert.Equal(language == "de" ? ["Ordner oder NAS wählen", "Mit MatBu verbinden"] : ["Choose a folder or NAS", "Connect to MatBu"], window.FootWords);
            // The menu is there from the first start, every page of it leads somewhere and the version is readable.
            var menu = Assert.Single(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<MatDesktop.MatNav>());
            Assert.True(menu.IsEffectivelyVisible);
            var version = Assert.IsType<TextBlock>(menu.VersionButton.Content);
            Assert.DoesNotContain(version.TextLayout.TextLines, line => line.HasCollapsed);
            window.Go(MainWindow.Place.Restore);
            await Until(() => Texts(window).Contains(language == "de" ? "Es gibt noch keine Sicherung." : "There is no backup yet."));
            await Shot("0-restore");
            window.Go(MainWindow.Place.History);
            Assert.IsType<HistoryPage>(window.Current);
            await Until(() => Texts(window).Contains(language == "de" ? "Noch keine Sicherung." : "No backup yet."));
            window.Go(MainWindow.Place.Settings);
            var settings = Assert.IsType<SettingsPage>(window.Current);
            foreach (var tab in Enum.GetValues<SettingsTab>())
            {
                settings.Choose(tab);
                await Shot("0-settings-" + tab.ToString().ToLowerInvariant());
            }
            window.Go(MainWindow.Place.About);
            await Shot("0-about");
            window.Go(MainWindow.Place.Targets);
            await Shot("0-targets");
            window.Go(MainWindow.Place.Overview);
            Assert.IsType<TargetPage>(window.Current);
            window.Go(MainWindow.Place.Connect);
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
            connect.Address = "https://matbu.example.com";
            connect.Connect();
            var address = await asked.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await Shot("2-code");
            server.Confirm(address[(address.LastIndexOf('=') + 1)..]);

            await Until(() => window.Current is JobPage);
            Assert.Equal("matbu.example.com", window.FootWords[1]);
            var folders = (JobPage)window.Current!;
            folders.Add(server.Folder("Dokumente"), true);
            folders.Add(server.Folder("Bilder"), true);
            await Shot("3-folders");
            Assert.Equal(2, Boxes(window).Count());
            folders.Save();
            await Until(() => window.Current is OverviewPage && backups.Overall is { State: JobState.Ready, LastBackup: not null });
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
            ((SettingsPage)window.Current!).Choose(SettingsTab.Connections);
            await Shot("8-settings");
            window.Go(MainWindow.Place.Job, backups.Jobs[0].Job);
            await Shot("9-edit");

            // A second one without a server, to a folder that stands for a drive.
            var drive = Directory.CreateDirectory(server.Folder("Backup-Platte")).FullName;
            window.Go(MainWindow.Place.Target);
            var target = Assert.IsType<TargetPage>(window.Current);
            target.Path = "Backup";
            await target.NextAsync();
            Assert.NotNull(target.Problem);
            target.Choose(MatBuDesktop.Core.Models.TargetKind.Share);
            target.Path = Path.Combine(drive, "nicht da");
            await target.NextAsync();
            Assert.Same(target, window.Current);
            Assert.NotNull(target.Problem);
            await Shot("10-target");
            target.Choose(MatBuDesktop.Core.Models.TargetKind.Folder);
            target.Path = drive;
            await target.NextAsync();
            await Shot("11-drive");
            Assert.IsType<JobPage>(window.Current).Save();
            await Until(() => backups.Jobs.Count == 2 && backups.Jobs[1].Status is { State: JobState.Ready, LastBackup: not null });
            await Until(() => Texts(window).Count(text => text?.Contains(language == "de" ? "davon" : "of it new") == true) == 2);
            await Shot("12-two");
            Assert.True(Directory.Exists(Path.Combine(drive, "MatBu")));
            Assert.Equal(["Backup-Platte", "matbu.example.com"], window.FootWords);
            window.Go(MainWindow.Place.Targets);
            await Shot("12-targets");
            window.Go(MainWindow.Place.History);
            await Until(() => Texts(window).Contains("Backup-Platte") && Texts(window).Contains(language == "de" ? "Gesichert" : "Backed up"));
            await Shot("12-history");
            menu.IsFolded = true;
            Assert.True(core.Settings.Read().IsMenuFolded);
            await Shot("12-folded");
            menu.IsFolded = false;
            window.Go(MainWindow.Place.Overview);
            Directory.Move(drive, drive + " weg");
            await backups.RefreshAsync(default);
            await backups.Jobs[0].PauseAsync();
            await Shot("13-away");
            Assert.Equal((JobState.Paused, JobState.Missing), (backups.Jobs[0].Status.State, backups.Jobs[1].Status.State));
            window.RestoreFrom(drive + " weg");
            await Until(() => Texts(window).Contains("Dokumente"));
            await Shot("14-only-restore");
            server.DisconnectAll();
            window.Go(MainWindow.Place.Overview);
            await backups.RefreshAsync(default);
            await Until(() => backups.Overall is { State: JobState.Disconnected });
            await Shot("15-disconnected");
            // The narrowest window: the menu gives way, nothing is cut off at the right.
            (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
            await Shot("16-narrow");
            Assert.DoesNotContain(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Button>().Where(item => item.IsEffectivelyVisible), item => Avalonia.VisualExtensions.TranslatePoint(item, new Point(item.Bounds.Width, 0), window) is { } end && end.X > window.Bounds.Width);
            window.Go(MainWindow.Place.Targets);
            await Shot("16-narrow-targets");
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
