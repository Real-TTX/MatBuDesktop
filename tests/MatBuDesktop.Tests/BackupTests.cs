using System.Security.Cryptography;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using Xunit;

namespace MatBuDesktop.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly TestServer _server = new();
    private readonly string _data;

    public BackupTests() => _data = Directory.CreateDirectory(_server.Folder("")).FullName.TrimEnd(Path.DirectorySeparatorChar);

    public void Dispose() => _server.Dispose();

    private string Write(string path, int length) => _server.Write(path, length);
    private MatBuApp Start() => _server.Start();

    private async Task<MatBuApp> ConnectAsync()
    {
        var app = Start();
        await app.ConnectAsync("http://localhost", start => { _server.Confirm(start.UserCode); return Task.CompletedTask; }, default);
        app.Settings.Update(settings => settings with { Jobs = [new BackupJob { Id = "eins", Name = "MatBu", Folders = [_data] }] });
        return app;
    }

    [Fact]
    public async Task A_run_goes_on_after_the_line_broke_and_the_program_ended_and_everything_comes_back()
    {
        for (var number = 0; number < 12; number++) Write($"ordner {number}/bild.bin", 3 << 20);
        Write("brief ä.txt", 12);
        Write("leer.txt", 0);
        string runId;
        using (var app = await ConnectAsync())
        {
            // The line dies in the middle, and before it comes back somebody switches the computer off.
            using var off = new CancellationTokenSource();
            _server.Way.BreakAfter("put", 2);
            var waits = new Progress(item => { if (item.Stage == BackupStage.Waiting) off.Cancel(); });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BackupService(app, app.FindJob("eins")!) { Patience = TimeSpan.FromSeconds(1) }.RunAsync(waits, off.Token));
            runId = app.StateOf("eins").Read().RunId;
            Assert.NotEmpty(runId);
        }

        _server.Way.Repair();
        using var again = Start();
        var result = await new BackupService(again, again.FindJob("eins")!).RunAsync(null, default);
        Assert.Equal((BackupOutcome.Completed, 14L, 0L), (result.Outcome, result.Details!.Snapshot.Stats.Files, result.Details.WarningCount));
        Assert.Equal(runId, result.Details.Snapshot.RunId);
        Assert.Empty(again.StateOf("eins").Read().RunId);

        var computer = Assert.Single(await again.Client().ComputersAsync(default));
        await new RestoreService(again, again.FindJob("eins")!).RunAsync(Assert.Single(computer.Versions).Id, [], Path.Combine(_data + "-zurück"), null, default);
        Assert.Equal(Hashes(_data), Hashes(Path.Combine(_data + "-zurück", ComputerPaths.ToBackup(_data))));
    }

    [Fact]
    public async Task A_second_backup_at_the_same_time_and_a_disconnected_computer_are_refused()
    {
        Write("a.txt", 5);
        using var app = await ConnectAsync();
        using (new FileStream(LockOf(app), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<AlreadyRunningException>(() => new BackupService(app, app.FindJob("eins")!).RunAsync(null, default));
        _server.DisconnectAll();
        Assert.True((await Assert.ThrowsAsync<MatBuException>(() => new BackupService(app, app.FindJob("eins")!).RunAsync(null, default))).IsDisconnected);
    }

    [Fact]
    public async Task What_is_left_out_and_what_the_system_puts_down_for_itself_does_not_come_along()
    {
        Write("behalten/a.txt", 5);
        Write("behalten/Thumbs.db", 5);
        Write("cache/b.txt", 5);
        var folder = _data;
        await using var source = new ComputerSource("PC", [folder, Path.Combine(folder, "behalten"), Path.Combine(Path.GetDirectoryName(_data)!, "gibt es nicht")], [Path.Combine(folder, "cache")]);
        var found = new List<SourceEntry>();
        await foreach (var item in source.ScanAsync(default)) found.Add(item);
        Assert.Equal(["a.txt"], found.Where(item => item.Entry.Type == EntryType.File && item.Error is null).Select(item => item.Entry.Name));
        // A chosen folder that is missing is told, so its last version stays.
        Assert.Equal("gibt es nicht", Assert.Single(found, item => item.Error is not null).Entry.Name);
        Assert.Equal(found.Select(item => item.Entry.Path).Distinct().Count(), found.Count);
    }

    [Fact]
    public async Task By_itself_it_backs_up_when_it_is_time_and_not_while_it_is_paused()
    {
        Write("a.txt", 5);
        using var app = await ConnectAsync();
        var time = new Clock();
        await using var backups = new Backups(app, time, isAutomatic: false);
        await backups.RefreshAsync(default);
        var backup = Assert.Single(backups.Jobs);
        Assert.True(backup.IsDue());
        await RunAsync(backup);
        Assert.Equal((JobState.Ready, false), (backup.Status.State, backup.IsDue()));
        time.Now += TimeSpan.FromHours(4.1);
        Assert.True(backup.IsDue());
        backups.Save(backup.Job with { EveryHours = 0 });
        Assert.False(backup.IsDue());
        backups.Save(backup.Job with { EveryHours = 1 });
        await backup.PauseAsync();
        Assert.Equal((JobState.Paused, false), (backup.Status.State, backup.IsDue()));
        // Starting by hand ends the pause; a failure waits a while before the next try.
        using (new FileStream(LockOf(app), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)) await RunAsync(backup, isDone: false);
        Assert.Equal((JobState.Failed, false), (backup.Status.State, backup.IsDue()));
        time.Now += TimeSpan.FromMinutes(16);
        Assert.True(backup.IsDue());
        time.Now += TimeSpan.FromDays(8);
        app.StateOf("eins").Update(state => state with { LastError = "" });
        Assert.Equal(JobState.Overdue, backup.Status.State);
    }

    private static string LockOf(MatBuApp app) => Path.Combine(Directory.CreateDirectory(Path.Combine(app.Paths.DataFolder, "jobs")).FullName, "eins.lock");

    private static async Task RunAsync(JobBackup backup, bool isDone = true)
    {
        backup.Start();
        for (var round = 0; round < 600 && backup.Status.Progress is not null; round++) await Task.Delay(50);
        Assert.Equal(isDone, backup.Status.State == JobState.Ready);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void A_share_has_a_name_and_is_never_inside_of_a_folder_of_this_computer()
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal("sicherung (nas)", Backups.NameOf(@"\\nas\sicherung"));
        Assert.Equal("anna (nas)", Backups.NameOf(@"\\nas\sicherung\anna\"));
        Assert.False(ComputerPaths.IsInside(@"\\nas\sicherung", @"C:\"));
        Assert.True(ComputerPaths.IsInside(@"C:\Users\Anna", @"c:\"));
        Assert.False(ComputerPaths.IsInside(@"C:\Users\Annabell", @"C:\Users\Anna"));
        Assert.True(FolderSpace.Of(Path.GetTempPath())!.Value.FreeBytes > 0);
    }

    [Theory]
    [InlineData(@"C:\Users\Anna\", "C/Users/Anna"), InlineData(@"d:\", "D")]
    public void A_drive_is_the_first_folder_of_a_version(string local, string backup)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(backup, ComputerPaths.ToBackup(local));
        Assert.Equal(local.TrimEnd('\\'), ComputerPaths.ToLocal(backup)!.TrimEnd('\\'), ignoreCase: true);
        Assert.Throws<ArgumentException>(() => ComputerPaths.ToBackup(@"\\nas\daten"));
    }

    private static List<string> Hashes(string folder) =>
        [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file) + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))).Order(StringComparer.Ordinal)];

    private sealed class Progress(Action<BackupProgress> report) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => report(value);
    }
}
