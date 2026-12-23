using System.Security.Cryptography;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using Xunit;

namespace MatBuDesktop.Tests;

/// <summary>Backups without a server, to a folder that stands for a drive or a share.</summary>
public sealed class FolderBackupTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "matbu-client-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly string _data, _drive;
    private readonly Clock _time = new();

    public FolderBackupTests() => (_data, _drive) = (Directory.CreateDirectory(Path.Combine(_root, "daten")).FullName, Directory.CreateDirectory(Path.Combine(_root, "platte")).FullName);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private MatBuApp Start(string computer = "client") => new(new AppPaths(Path.Combine(_root, computer)) { IsSeparate = true }, "test", time: _time);
    private BackupJob Job => new() { Target = _drive, Folders = [_data] };
    private void Write(string path, int length)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_data, path))!);
        File.WriteAllBytes(Path.Combine(_data, path), RandomNumberGenerator.GetBytes(length));
    }

    private static async Task<JobStatus> RunAsync(JobBackup job)
    {
        job.Start();
        await job.Ended.WaitAsync(TimeSpan.FromSeconds(60));
        return job.Status;
    }

    private async Task<Dictionary<string, string>> RestoreAsync(MatBuApp app, BackupJob job, string version)
    {
        var target = Path.Combine(_root, "zurück-" + Guid.NewGuid().ToString("N")[..6]);
        var report = await new RestoreService(app, job).RunAsync(version, [], target, null, default);
        Assert.Equal(0, report.ErrorCount);
        return Hashes(Path.Combine(target, ComputerPaths.ToBackup(_data)));
    }

    private static Dictionary<string, string> Hashes(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(file => Path.GetRelativePath(folder, file), file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));

    [Fact]
    public async Task Backing_up_again_right_after_a_backup_is_not_forgotten()
    {
        Write("a.txt", 700);
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var job = backups.Save(Job);
        for (var count = 1; count <= 5; count++)
        {
            Write("a.txt", 700 + count);
            job.Start();
            var limit = Environment.TickCount64 + 60_000;
            // As soon as the button is there again, without a pause.
            while (job.Status.IsBusy && Environment.TickCount64 < limit) await Task.Yield();
        }
        await job.Ended.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal((JobState.Ready, ""), (job.Status.State, job.Status.Reason));
        Assert.Equal(5, Assert.Single(await app.PlaceOf(job.Job).ComputersAsync(isOnlyThis: false, default)).Versions.Count);
    }

    [Fact]
    public async Task Every_version_comes_back_as_it_was_and_only_what_is_new_takes_room()
    {
        Write("bilder/a.bin", 9 << 20);
        Write("brief ä.txt", 700);
        var first = Hashes(_data);
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var job = backups.Save(Job);
        Assert.Equal("platte", job.Job.Name);
        var status = await RunAsync(job);
        Assert.Equal((JobState.Ready, ""), (status.State, status.Reason));
        Assert.InRange(status.Place!.UsedBytes, 9 << 20, 10 << 20);
        Assert.True(status.Place.FreeBytes > 0);

        File.Delete(Path.Combine(_data, "brief ä.txt"));
        Write("neu.bin", 1 << 20);
        status = await RunAsync(job);
        Assert.Equal(JobState.Ready, status.State);
        Assert.InRange(status.Place!.UsedBytes, 10 << 20, 11 << 20);

        var computer = Assert.Single(await app.PlaceOf(job.Job).ComputersAsync(isOnlyThis: false, default));
        Assert.True(computer.IsThis);
        Assert.Equal(2, computer.Versions.Count);
        Assert.Equal(Hashes(_data), await RestoreAsync(app, job.Job, computer.Versions[0].Id));
        Assert.Equal(first, await RestoreAsync(app, job.Job, computer.Versions[1].Id));
        // Nothing stays open: the drive can be unplugged.
        Directory.Move(_drive, _drive + "-weg");
    }

    [Fact]
    public async Task A_drive_that_is_away_is_waited_for_and_another_one_is_never_taken_for_it()
    {
        Write("a.bin", 100_000);
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var job = backups.Save(Job);
        await backups.StartDueAsync();
        for (var round = 0; round < 600 && job.Status.IsBusy; round++) await Task.Delay(50);
        Assert.Equal((JobState.Ready, false), (job.Status.State, job.IsDue()));

        Directory.Move(_drive, _drive + "-weg");
        _time.Now += TimeSpan.FromHours(5);
        await backups.StartDueAsync();
        Assert.Equal((JobState.Missing, false), (job.Status.State, job.Status.IsBusy));
        // By hand as well: it is said, and nothing has failed.
        Assert.Equal(JobState.Missing, (await RunAsync(job)).State);
        Assert.False(Directory.Exists(_drive));

        // Another drive has got the same letter.
        Directory.CreateDirectory(_drive);
        Assert.Equal(JobState.Failed, (await RunAsync(job)).State);
        Assert.Empty(Directory.GetFileSystemEntries(_drive));

        Directory.Delete(_drive, recursive: true);
        Directory.Move(_drive + "-weg", _drive);
        var status = await RunAsync(job);
        Assert.Equal((JobState.Ready, ""), (status.State, status.Reason));
        Assert.Equal(2, Assert.Single(await app.PlaceOf(job.Job).ComputersAsync(true, default)).Versions.Count);
    }

    [Fact]
    public async Task What_was_interrupted_goes_on_after_a_restart()
    {
        for (var number = 0; number < 30; number++) Write($"ordner {number}/bild.bin", 4 << 20);
        string id, runId;
        using (var app = Start())
        {
            await using var backups = new Backups(app, _time, isAutomatic: false);
            var job = backups.Save(Job);
            id = job.Id;
            job.Start();
            for (var round = 0; round < 6000 && job.Status.Progress?.Details is not { SentBytes: > 0 }; round++) await Task.Delay(5);
        }
        using var again = Start();
        runId = again.StateOf(id).Read().RunId;
        Assert.NotEmpty(runId);
        await using var later = new Backups(again, _time, isAutomatic: false);
        Assert.True(later.Jobs[0].IsDue());
        var result = await new BackupService(again, later.Jobs[0].Job).RunAsync(null, default);
        Assert.Equal((runId, 30L), (result.Details!.Snapshot.RunId, result.Details.Snapshot.Stats.Files));
        Assert.Equal(Hashes(_data), await RestoreAsync(again, later.Jobs[0].Job, Assert.Single((await again.PlaceOf(later.Jobs[0].Job).ComputersAsync(true, default))[0].Versions).Id));
    }

    [Fact]
    public async Task After_setting_up_the_computer_anew_the_old_backups_can_be_read_and_stay_as_they_are()
    {
        Write("a.bin", 300_000);
        var before = Hashes(_data);
        using (var old = Start())
        {
            await using var backups = new Backups(old, _time, isAutomatic: false);
            Assert.Equal(JobState.Ready, (await RunAsync(backups.Save(Job))).State);
        }
        using var app = Start("neu aufgesetzt");
        // Without a job, only to restore; whoever chooses the folder inside means the drive.
        var inside = Directory.GetDirectories(Path.Combine(_drive, "MatBu"))[0];
        Assert.Equal((_drive, _drive), (FolderPlace.TargetOf(inside), FolderPlace.TargetOf(_drive)));
        var only = new BackupJob { Target = _drive };
        var found = Assert.Single(await app.PlaceOf(only).ComputersAsync(false, default));
        Assert.False(found.IsThis);
        Assert.Equal(before, await RestoreAsync(app, only, Assert.Single(found.Versions).Id));

        Write("b.bin", 1000);
        await using var now = new Backups(app, _time, isAutomatic: false);
        Assert.Equal(JobState.Ready, (await RunAsync(now.Save(Job))).State);
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(_drive, "MatBu")).Length);
        Assert.Equal([1, 1], (await app.PlaceOf(now.Jobs[0].Job).ComputersAsync(false, default)).Select(item => item.Versions.Count));
    }

    [Fact]
    public async Task Old_versions_go_but_never_the_last_ones()
    {
        using var app = Start();
        await using var backups = new Backups(app, isAutomatic: false);
        var job = backups.Save(Job with { KeepDays = 30, KeepAtLeast = 3 });
        var start = _time.Now;
        async Task<string> RunOnAsync(int day)
        {
            _time.Now = start.AddDays(day);
            Write("a.bin", 2 << 20);
            Assert.Equal((JobState.Ready, ""), (await RunAsync(job)) is var status ? (status.State, status.Reason) : default);
            return string.Join(", ", Assert.Single(await app.PlaceOf(job.Job).ComputersAsync(true, default)).Versions.Select(item => (int)Math.Round((item.Date - start).TotalDays)).Order());
        }
        Assert.Equal("0", await RunOnAsync(0));
        Assert.Equal("0, 10", await RunOnAsync(10));
        // Forty days later the first two are old, but they are among the last three.
        Assert.Equal("0, 10, 50", await RunOnAsync(50));
        Assert.Equal("10, 50, 55", await RunOnAsync(55));
        Assert.Equal("50, 55, 60", await RunOnAsync(60));
        Assert.Equal("50, 55, 60, 79", await RunOnAsync(79));
        // Their room is free again, two weeks after they have gone.
        Assert.InRange(job.Status.Place!.UsedBytes, 8 << 20, 9 << 20);
        backups.Save(job.Job with { KeepDays = 0 });
        Assert.Equal("50, 55, 60, 79, 400", await RunOnAsync(400));
    }

    [Fact]
    public async Task What_is_damaged_at_the_target_is_found_and_the_next_backup_puts_it_right()
    {
        for (var number = 0; number < 3; number++) Write($"{number}.bin", 3 << 20);
        using var app = Start();
        await using var backups = new Backups(app, isAutomatic: false);
        var job = backups.Save(Job);
        Assert.Equal(JobState.Ready, (await RunAsync(job)).State);
        var pack = new DirectoryInfo(Path.Combine(_drive, "MatBu")).GetFiles("*", SearchOption.AllDirectories).MaxBy(file => file.Length)!;
        using (var file = pack.Open(FileMode.Open, FileAccess.ReadWrite))
        {
            file.Position = file.Length / 2;
            file.Write(new byte[64]);
        }
        var version = Assert.Single((await app.PlaceOf(job.Job).ComputersAsync(true, default))[0].Versions).Id;
        var target = Path.Combine(_root, "beschädigt");
        try { Assert.NotEqual(0, (await new RestoreService(app, job.Job).RunAsync(version, [], target, null, default)).ErrorCount); }
        catch (RepositoryException) { }
        Assert.Equal(JobState.Damaged, (await RunAsync(job)).State);
        await RunAsync(job);
        Assert.Equal((JobState.Ready, ""), (job.Status.State, job.Status.Reason));
        Assert.All((await app.PlaceOf(job.Job).ComputersAsync(true, default))[0].Versions, item => Assert.False(item.IsDamaged));
        Assert.Equal(Hashes(_data), await RestoreAsync(app, job.Job, (await app.PlaceOf(job.Job).ComputersAsync(true, default))[0].Versions[0].Id));
    }

    [Fact]
    public async Task While_many_files_are_missing_nothing_old_goes_until_the_person_has_said_so()
    {
        for (var number = 0; number < 200; number++) Write($"datei {number}.bin", 2000);
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var job = backups.Save(Job with { KeepDays = 1, KeepAtLeast = 1 });
        for (var number = 0; number < 200; number += 2) File.Delete(Path.Combine(_data, $"datei {number}.bin"));
        Assert.Equal(JobState.Ready, (await RunAsync(job)).State);
        foreach (var file in Directory.GetFiles(_data).Skip(5)) File.Delete(file);
        Assert.Equal(JobState.Held, (await RunAsync(job)).State);
        _time.Now += TimeSpan.FromDays(5);
        await RunAsync(job);
        Assert.Equal((JobState.Held, 3), (job.Status.State, (await app.PlaceOf(job.Job).ComputersAsync(true, default))[0].Versions.Count));
        job.Release();
        Assert.Equal(JobState.Ready, job.Status.State);
        _time.Now += TimeSpan.FromDays(5);
        await RunAsync(job);
        Assert.Single((await app.PlaceOf(job.Job).ComputersAsync(true, default))[0].Versions);
    }

    [Fact]
    public async Task A_target_inside_of_a_chosen_folder_is_not_backed_up_and_two_jobs_share_a_drive()
    {
        Write("a.bin", 50_000);
        var inside = Directory.CreateDirectory(Path.Combine(_data, "sicherung")).FullName;
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var first = backups.Save(new BackupJob { Target = inside, Folders = [_data] });
        await RunAsync(first);
        await RunAsync(first);
        Assert.All(Assert.Single(await app.PlaceOf(first.Job).ComputersAsync(true, default)).Versions, version => Assert.Equal(50_000, version.Bytes));
        Assert.Throws<ArgumentException>(() => backups.Save(new BackupJob { Target = inside, Folders = [Path.Combine(inside, "MatBu")] }));

        var second = backups.Save(new BackupJob { Target = inside, Folders = [_data], Name = "Zweite" });
        first.Start();
        Assert.Equal(JobState.Ready, (await RunAsync(second)).State);
        for (var round = 0; round < 600 && first.Status.IsBusy; round++) await Task.Delay(50);
        Assert.Equal(JobState.Ready, first.Status.State);
        Assert.Single(Directory.GetDirectories(Path.Combine(inside, "MatBu")));
        Assert.Equal(2, (await app.PlaceOf(second.Job).ComputersAsync(false, default)).Count);
        await backups.RemoveAsync(second.Id);
        Assert.Equal(first.Id, Assert.Single(app.Settings.Read().Jobs).Id);
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
