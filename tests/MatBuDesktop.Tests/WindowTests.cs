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

            Task Shot(string name, Window? other = null) => ShotAsync(other ?? window, $"{language}-{name}");
        }, CancellationToken.None));
    }

    [Theory]
    [InlineData("de"), InlineData("en")]
    public async Task Encrypt_a_drive_lose_the_key_and_get_everything_back(string language)
    {
        // For the pictures both tests use the same place: no name here is one of the other.
        if (Environment.GetEnvironmentVariable("MATBU_SHOTS_DATA") is { Length: > 0 } && language != "de") return;
        var isGerman = language == "de";
        using var server = new TestServer();
        server.Write("Verträge/Mietvertrag.pdf", 1_900_000);
        var (drive, kept) = (Directory.CreateDirectory(server.Folder("USB-Platte")).FullName, server.Folder("Schlüssel.txt"));
        using var session = HeadlessUnitTestSession.StartNew(typeof(WindowTests));
        Assert.True(await session.Dispatch(async () =>
        {
            App.UseLanguage(language);
            if (Environment.GetEnvironmentVariable("MATBU_SHOTS_THEME") == "dark") Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            JobPage.Known = () => [];
            string keyText;
            using (var core = server.Start())
            {
                await using var backups = new Backups(core, isAutomatic: false);
                var window = new MainWindow(core, backups);
                window.Show();
                var target = Assert.IsType<TargetPage>(window.Current);
                (target.Path, target.IsEncrypted) = (drive, true);
                await Shot(window, "20-target");
                await target.NextAsync();

                // Nothing goes on, and nothing is at the drive, before the person says that the key is kept.
                var page = Assert.IsType<KeyPage>(window.Current);
                keyText = page.KeyText;
                await Shot(window, "21-key");
                Assert.Contains(Texts(window), text => text?.Replace('\n', '-') == keyText);
                page.Next();
                Assert.Same(page, window.Current);
                await page.WriteAsync(Path.Combine(drive, "Schlüssel.txt"));
                Assert.Empty(Directory.GetFileSystemEntries(drive));
                await page.WriteAsync(kept);
                Assert.Equal(keyText, Core.Infrastructure.KeyStore.Parse(File.ReadAllText(kept)).ToRecoveryText());
                await Shot(window, "22-key-saved");
                // The one that was just saved stays the one, back and forth.
                Click(window, isGerman ? "Zurück" : "Back");
                await Assert.IsType<TargetPage>(window.Current).NextAsync();
                page = Assert.IsType<KeyPage>(window.Current);
                Assert.Equal((keyText, false), (page.KeyText, page.CanGoOn));
                page.IsKept = true;
                Assert.Empty(Directory.GetFileSystemEntries(drive));
                page.Next();

                var folders = Assert.IsType<JobPage>(window.Current);
                folders.Add(server.Folder("Verträge"), true);
                await Shot(window, "23-folders");
                folders.Save();
                await Until(() => window.Current is OverviewPage && backups.Overall is { State: JobState.Ready, LastBackup: not null });
                Assert.Null(window.NewKey);
                window.Go(MainWindow.Place.Targets);
                await Shot(window, "24-targets");
                Assert.Contains(Texts(window), text => text?.EndsWith(isGerman ? "· verschlüsselt" : "· encrypted", StringComparison.Ordinal) == true);
                window.Go(MainWindow.Place.Job, backups.Jobs[0].Job);
                Assert.Single(Drawn(window).OfType<TabControl>()).SelectedIndex = 2;
                await Shot(window, "25-general");
                Click(window, isGerman ? "Schlüssel anzeigen" : "Show the key");
                Assert.Equal(keyText, Assert.IsType<KeyPage>(window.Current).KeyText);
                await Shot(window, "26-key-again");
                await NarrowAsync(window, "27-narrow-key");
                window.Close();
            }

            server.LoseKeys();
            using (var core = server.Start())
            {
                await using var backups = new Backups(core, isAutomatic: false);
                var window = new MainWindow(core, backups);
                window.Show();
                await backups.RefreshAsync(default);
                Assert.Equal(JobState.Locked, backups.Overall!.State);
                await Shot(window, "28-locked");
                window.Go(MainWindow.Place.Targets);
                await Shot(window, "29-targets-locked");
                Click(window, isGerman ? "Schlüssel eingeben" : "Enter the key");
                var page = Assert.IsType<UnlockPage>(window.Current);
                page.Key = keyText[..^1];
                await page.UnlockAsync();
                Assert.NotNull(page.Problem);
                await Shot(window, "30-unlock");
                // The key of another computer at the same target does not help this one.
                var foreign = MatBu.Services.Repository.RepositoryKey.Create();
                using (var other = server.Start("anderer Computer"))
                {
                    other.Keys.Save(foreign);
                    await using (await other.Repositories.OpenAsync(Path.Combine(drive, "MatBu"), "anderer", "", foreign.Id, isReadOnly: false, mayCreate: true, default)) { }
                }
                page.Key = foreign.ToRecoveryText();
                await page.UnlockAsync();
                Assert.Same(page, window.Current);
                Assert.NotNull(page.Problem);
                Directory.Delete(Path.Combine(drive, "MatBu", "anderer"), recursive: true);
                await NarrowAsync(window, "31-narrow-unlock");

                // Also from where somebody wants a file back.
                window.Go(MainWindow.Place.Restore);
                var restore = Assert.IsType<RestorePage>(window.Current);
                await Until(() => restore.KeyEntry is not null);
                await Shot(window, "32-restore-locked");
                restore.KeyEntry!.Text = File.ReadAllText(kept);
                await restore.UnlockAsync();
                await Until(() => Texts(window).Contains("Mietvertrag.pdf") || Texts(window).Contains("Verträge"));
                Assert.Null(restore.KeyEntry);
                await Until(() => backups.Overall!.State == JobState.Ready);
                restore.Choose(ComputerPaths.ToBackup(server.Folder("Verträge")));
                await restore.RestoreAsync(server.Folder("zurück mit Schlüssel"));
                Assert.Equal(File.ReadAllBytes(Path.Combine(server.Folder("Verträge"), "Mietvertrag.pdf")), File.ReadAllBytes(Assert.Single(Directory.GetFiles(server.Folder("zurück mit Schlüssel"), "Mietvertrag.pdf", SearchOption.AllDirectories))));
                window.Close();
            }

            using (var core = server.Start("neuer Computer"))
            {
                await using var backups = new Backups(core, isAutomatic: false);
                var window = new MainWindow(core, backups);
                window.Show();
                var target = Assert.IsType<TargetPage>(window.Current);
                target.Path = drive;
                await target.NextAsync();
                await Shot(window, "33-unlock-new");
                Click(window, isGerman ? "Zurück" : "Back");
                target = Assert.IsType<TargetPage>(window.Current);
                // Without the old key there is a new one to keep, also when nobody has asked for encryption.
                Assert.False(Assert.Single(Boxes(window)).IsChecked);
                await target.NextAsync();
                Assert.IsType<UnlockPage>(window.Current).Skip();
                Assert.NotEqual(keyText, Assert.IsType<KeyPage>(window.Current).KeyText);
                window.Go(MainWindow.Place.Target);
                target = Assert.IsType<TargetPage>(window.Current);
                target.Path = drive;
                await target.NextAsync();
                var page = Assert.IsType<UnlockPage>(window.Current);
                page.Key = keyText;
                await page.UnlockAsync();
                // With the old key there is nothing new to keep.
                Assert.IsType<JobPage>(window.Current);
                Assert.NotNull(core.Keys.Find(Core.Infrastructure.KeyStore.Parse(keyText).Id));

                var open = Directory.CreateDirectory(server.Folder("Offene Platte")).FullName;
                await RunAsync(backups.Save(new Core.Models.BackupJob { Target = open, Folders = [server.Folder("Verträge")] }));
                window.Go(MainWindow.Place.Target);
                target = Assert.IsType<TargetPage>(window.Current);
                (target.Path, target.IsEncrypted) = (open, true);
                await target.NextAsync();
                Assert.NotNull(target.Problem);
                await Shot(window, "34-readable");
                window.Close();
            }
            return true;

            Task Shot(Window window, string name) => ShotAsync(window, $"{language}-{name}");

            async Task NarrowAsync(Window window, string name)
            {
                var (width, height) = (window.Width, window.Height);
                (window.Width, window.Height) = (window.MinWidth, window.MinHeight);
                await Shot(window, name);
                Assert.DoesNotContain(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window).OfType<Button>().Where(item => item.IsEffectivelyVisible), item => Avalonia.VisualExtensions.TranslatePoint(item, new Point(item.Bounds.Width, 0), window) is { } end && end.X > window.Bounds.Width);
                (window.Width, window.Height) = (width, height);
            }
        }, CancellationToken.None));
    }

    private static async Task RunAsync(JobBackup job)
    {
        job.Start();
        await job.Ended.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(JobState.Ready, job.Status.State);
    }

    /// <summary>What a page shows is there only once it has been laid out.</summary>
    private static IEnumerable<Visual> Drawn(Window window)
    {
        window.UpdateLayout();
        return Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window);
    }

    private static void Click(Window window, string text) => Drawn(window).OfType<Button>().First(item => item.IsEffectivelyVisible && Avalonia.Automation.AutomationProperties.GetName(item) == text)
        .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private static async Task ShotAsync(Window window, string name)
    {
        for (var round = 0; round < 25; round++)
        {
            await Task.Delay(20);
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
        using var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("MATBU_SHOTS") is { Length: > 0 } folder) frame.Save(Path.Combine(Directory.CreateDirectory(folder).FullName, name + ".png"));
    }

    private static IEnumerable<CheckBox> Boxes(Window window) => Drawn(window).OfType<CheckBox>();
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
