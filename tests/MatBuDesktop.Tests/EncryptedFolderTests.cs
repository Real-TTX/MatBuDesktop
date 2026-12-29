using System.Text;
using System.Text.Json.Nodes;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using Xunit;

namespace MatBuDesktop.Tests;

/// <summary>Encrypted backups without a server: whoever has the drive learns nothing, and whoever has the key gets everything back.</summary>
public sealed class EncryptedFolderTests : FolderTests
{
    private const string Secret = "Kuendigung-Lindenhof", Sentence = "Dieser Satz darf am Ziel nirgends lesbar sein. ";
    private readonly RepositoryKey _key = RepositoryKey.Create();

    /// <summary>As the window does it once the person has said that the key is kept.</summary>
    private BackupJob Encrypted(MatBuApp app, RepositoryKey? key = null)
    {
        app.Keys.Save(key ??= _key);
        return Job with { KeyId = key.Id };
    }

    private void WriteSecret() => Write($"{Secret}/{Secret}.txt", Encoding.UTF8.GetBytes(Sentence));
    private string Repository => Assert.Single(Directory.GetDirectories(Path.Combine(_drive, "MatBu")));

    /// <summary>Files in which one of the words stands as it is, in their name or their content.</summary>
    private static List<string> Readable(string folder)
    {
        byte[][] words = [Encoding.UTF8.GetBytes(Secret), Encoding.Unicode.GetBytes(Secret), Encoding.UTF8.GetBytes(Sentence.Trim())];
        return [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Where(file => file.Contains(Secret, StringComparison.Ordinal) || words.Any(word => ReadShared(file).AsSpan().IndexOf(word) >= 0))];
    }

    private static byte[] ReadShared(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var content = new byte[stream.Length];
        stream.ReadExactly(content);
        return content;
    }

    /// <summary>For "nothing was written": every file with its content and its time.</summary>
    private string Everything() => string.Join('\n', Directory.GetFileSystemEntries(_drive, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(entry => $"{entry} {File.GetLastWriteTimeUtc(entry):O} {(File.Exists(entry) ? new FileInfo(entry).Length : 0)}"));

    private void LoseKeys(string computer = "client") => Directory.Delete(Path.Combine(_root, computer, "keys"), recursive: true);

    [Fact]
    public async Task Every_version_comes_back_and_neither_the_drive_nor_the_lists_on_the_computer_show_a_name()
    {
        WriteSecret();
        Write("bilder/a.bin", 6 << 20);
        var first = Hashes(_data);
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var job = backups.Save(Encrypted(app));
        Assert.Empty(Directory.GetFileSystemEntries(_drive));
        Assert.Equal((JobState.Ready, ""), await RunAsync(job) is var status ? (status.State, status.Reason) : default);
        File.Delete(Path.Combine(_data, "bilder", "a.bin"));
        Write("neu.bin", 1 << 20);
        Assert.Equal(JobState.Ready, (await RunAsync(job)).State);

        var versions = Assert.Single(await app.PlaceOf(job.Job).ComputersAsync(isOnlyThis: false, default)).Versions;
        Assert.Equal(Hashes(_data), await RestoreAsync(app, job.Job, versions[0].Id));
        Assert.Equal(first, await RestoreAsync(app, job.Job, versions[1].Id));

        Assert.Empty(Readable(_drive));
        var files = Directory.GetFiles(Repository, "*", SearchOption.AllDirectories);
        Assert.Equal(["LIESMICH.txt", "repository.json"], files.Where(file => !ReadShared(file).AsSpan().StartsWith("MBCRYPT1"u8)).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.True(files.Length > 6);

        // A second target that everybody may read: there the words are found, so the search is worth something. The lists of files on the computer stay sealed all the same.
        var open = Directory.CreateDirectory(Path.Combine(_root, "offen")).FullName;
        var other = backups.Save(Job with { Id = Guid.NewGuid().ToString("N"), Target = open });
        Assert.Equal(JobState.Ready, (await RunAsync(other)).State);
        Assert.NotEmpty(Readable(open));
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.All(Readable(Path.Combine(_root, "client")), file => Assert.Contains(Path.Combine("repositories", RepositoryIdOf(open)), file));
    }

    private static string RepositoryIdOf(string target) => JsonNode.Parse(File.ReadAllText(Directory.GetFiles(Path.Combine(target, "MatBu"), "repository.json", SearchOption.AllDirectories).Single()))!["id"]!.GetValue<string>();

    [Fact]
    public async Task Without_the_key_nothing_is_written_and_with_it_the_same_run_goes_on()
    {
        WriteSecret();
        string id;
        using (var app = Start())
        {
            await using var backups = new Backups(app, _time, isAutomatic: false);
            var job = backups.Save(Encrypted(app));
            id = job.Id;
            Assert.Equal(JobState.Ready, (await RunAsync(job)).State);
        }
        LoseKeys();
        Write("neu.bin", 1000);
        var before = Everything();
        using var again = Start();
        await using var later = new Backups(again, _time, isAutomatic: false);
        _time.Now += TimeSpan.FromDays(2);
        Assert.Equal(JobState.Locked, (await RunAsync(later.Jobs[0])).State);
        Assert.Equal((null, false, ""), (later.Jobs[0].Status.Next, later.Jobs[0].IsDue(), later.Jobs[0].Status.Reason));
        var runId = again.StateOf(id).Read().RunId;
        Assert.NotEmpty(runId);
        Assert.Equal(before, Everything());

        // It asks for exactly this key and says what is wrong with another one.
        var place = new FolderPlace(again, later.Jobs[0].Job);
        var text = _key.ToRecoveryText();
        var typo = (text[0] == 'A' ? "B" : "A") + text[1..];
        foreach (var wrong in new[] { "", "A-B", typo, RepositoryKey.Create().ToRecoveryText() }) await Assert.ThrowsAsync<ArgumentException>(() => place.UnlockAsync(wrong, isOnlyThis: true, default));
        Assert.True(Assert.Single(await place.ComputersAsync(isOnlyThis: false, default)).IsLocked);
        await Assert.ThrowsAsync<KeyMissingException>(() => place.ComputersAsync(isOnlyThis: true, default));

        // As the saved file has it, or typed in small letters.
        await place.UnlockAsync(KeyStore.ToFile(_key, "Platte").ToLowerInvariant(), isOnlyThis: true, default);
        Assert.False(later.Jobs[0].IsDue());
        await later.AskAgainAsync(default);
        Assert.True(later.Jobs[0].IsDue());
        Assert.Equal((JobState.Ready, ""), await RunAsync(later.Jobs[0]) is var status ? (status.State, status.Reason) : default);
        var versions = Assert.Single(await place.ComputersAsync(isOnlyThis: true, default)).Versions;
        Assert.Equal(2, versions.Count);
        Assert.Equal(Hashes(_data), await RestoreAsync(again, later.Jobs[0].Job, versions[0].Id));
    }

    [Fact]
    public async Task Another_computer_reads_them_with_the_key_and_goes_on_beside_them_with_the_same_one()
    {
        WriteSecret();
        var before = Hashes(_data);
        using (var old = Start())
        {
            await using var backups = new Backups(old, _time, isAutomatic: false);
            Assert.Equal(JobState.Ready, (await RunAsync(backups.Save(Encrypted(old)))).State);
        }
        using var app = Start("neu aufgesetzt");
        var only = new BackupJob { Target = _drive };
        var place = new FolderPlace(app, only);
        Assert.Equal(new TargetLook(false, "", IsLocked: true), await place.LookAsync(default));
        var locked = Assert.Single(await place.ComputersAsync(isOnlyThis: false, default));
        Assert.Equal((true, false, 0), (locked.IsLocked, locked.IsThis, locked.Versions.Count));
        await Assert.ThrowsAsync<KeyMissingException>(() => place.OpenVersionAsync(locked.Id + "/" + new string('a', 32), TimeSpan.FromSeconds(5), default));

        // The key of a third computer opens its backups there, but is not taken for that of this name.
        var third = RepositoryKey.Create();
        await using (await app.Repositories.OpenAsync(Path.Combine(_drive, "MatBu"), "dritter", "", Encrypted(app, third).KeyId, isReadOnly: false, mayCreate: true, default)) { }
        await Assert.ThrowsAsync<ArgumentException>(() => place.UnlockOwnAsync(third.ToRecoveryText(), default));
        Directory.Delete(Path.Combine(_drive, "MatBu", "dritter"), recursive: true);

        Assert.Equal(_key.Id, (await place.UnlockOwnAsync(_key.ToRecoveryText(), default)).KeyId);
        var found = Assert.Single(await place.ComputersAsync(isOnlyThis: false, default));
        Assert.False(found.IsLocked);
        Assert.Equal(before, await RestoreAsync(app, only, Assert.Single(found.Versions).Id));
        // The target is encrypted, and what comes now is too, without another key to keep.
        var look = await place.LookAsync(default);
        Assert.Equal(new TargetLook(false, _key.Id, false), look);
        await using var now = new Backups(app, _time, isAutomatic: false);
        Assert.Equal(JobState.Ready, (await RunAsync(now.Save(Job with { KeyId = look.KeyId }))).State);
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(_drive, "MatBu")).Length);
        Assert.Empty(Readable(_drive));
        Assert.Equal([1, 1], (await place.ComputersAsync(false, default)).Select(item => item.Versions.Count));
    }

    [Fact]
    public async Task Whoever_has_lost_the_key_can_begin_anew_beside_the_old_ones()
    {
        WriteSecret();
        using (var old = Start())
        {
            await using var backups = new Backups(old, _time, isAutomatic: false);
            await RunAsync(backups.Save(Encrypted(old)));
        }
        var before = Hashes(Repository);
        using var app = Start("neu aufgesetzt");
        await using var now = new Backups(app, _time, isAutomatic: false);
        var other = RepositoryKey.Create();
        var job = now.Save(Encrypted(app, other));
        Assert.Equal((JobState.Ready, ""), await RunAsync(job) is var status ? (status.State, status.Reason) : default);
        var folders = Directory.GetDirectories(Path.Combine(_drive, "MatBu")).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(2, folders.Count);
        Assert.Equal(before, Hashes(folders[0]));
        Assert.Equal([false, true], (await app.PlaceOf(job.Job).ComputersAsync(false, default)).Select(item => item.IsLocked).Order());
    }

    [Fact]
    public async Task Beside_encrypted_backups_of_this_computer_no_readable_ones_begin()
    {
        WriteSecret();
        using (var old = Start())
        {
            await using var backups = new Backups(old, _time, isAutomatic: false);
            await RunAsync(backups.Save(Encrypted(old)));
        }
        var before = Everything();
        using var app = Start("neu aufgesetzt");
        await using var now = new Backups(app, _time, isAutomatic: false);
        // Added while the drive was away, for example.
        var job = now.Save(Job);
        await Assert.ThrowsAsync<RepositoryKeyException>(() => new BackupService(app, job.Job).RunAsync(null, default));
        // Nor when the key is here.
        app.Keys.Save(_key);
        Assert.Equal(JobState.Failed, (await RunAsync(job)).State);
        Assert.NotEmpty(job.Status.Reason);
        Assert.Equal(before, Everything());
    }

    [Fact]
    public async Task Readable_backups_go_on_whatever_encrypted_ones_lie_at_the_target()
    {
        WriteSecret();
        var root = Path.Combine(_drive, "MatBu");
        using var other = Start("anderer");
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        // Those of another computer do not matter, neither for the first backup nor for the next one.
        await using (await other.Repositories.OpenAsync(root, "anderer", "", Encrypted(other).KeyId, isReadOnly: false, mayCreate: true, default)) { }
        var job = backups.Save(Job);
        Assert.Equal((JobState.Ready, ""), await RunAsync(job) is var first ? (first.State, first.Reason) : default);
        Assert.Equal(JobState.Ready, (await RunAsync(job)).State);
        // Nor do those of this name that came before, for a job that knows its own as well as for one that has to look for them.
        var name = app.StateOf(job.Id).Read().RepositoryFolder;
        Directory.Move(Path.Combine(root, name), Path.Combine(root, name + "-2"));
        app.StateOf(job.Id).Update(state => state with { RepositoryFolder = name + "-2" });
        Directory.Move(Path.Combine(root, "anderer"), Path.Combine(root, name));
        Assert.Equal((JobState.Ready, ""), await RunAsync(job) is var next ? (next.State, next.Reason) : default);
        Assert.Equal((JobState.Ready, ""), await RunAsync(backups.Save(Job with { Name = "Zweite" })) is var second ? (second.State, second.Reason) : default);
        Assert.Equal(2, Directory.GetDirectories(root).Length);
    }

    [Fact]
    public async Task A_job_that_misses_its_key_does_not_take_that_of_another_computer()
    {
        WriteSecret();
        var third = RepositoryKey.Create();
        BackupJob job;
        using (var app = Start())
        {
            await using var backups = new Backups(app, _time, isAutomatic: false);
            job = backups.Save(Encrypted(app)).Job;
            await RunAsync(backups.Jobs[0]);
            await using (await app.Repositories.OpenAsync(Path.Combine(_drive, "MatBu"), "dritter", "", Encrypted(app, third).KeyId, isReadOnly: false, mayCreate: true, default)) { }
        }
        LoseKeys();
        using var again = Start();
        var place = new FolderPlace(again, job);
        await Assert.ThrowsAsync<ArgumentException>(() => place.UnlockAsync(third.ToRecoveryText(), isOnlyThis: true, default));
        Assert.Null(again.Keys.Find(third.Id));
        // Whoever only wants to read them may enter it.
        await place.UnlockAsync(third.ToRecoveryText(), isOnlyThis: false, default);
        Assert.Equal(third, again.Keys.Find(third.Id));
        await place.UnlockAsync(_key.ToRecoveryText(), isOnlyThis: true, default);
        Assert.Equal(_key, again.Keys.Find(_key.Id));
    }

    [Fact]
    public async Task The_keys_of_this_computer_are_in_no_backup()
    {
        using var app = Start();
        app.Keys.Save(_key);
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var client = Path.Combine(_root, "client");
        var job = backups.Save(Job with { Folders = [client] });
        Assert.Equal(JobState.Ready, (await RunAsync(job)).State);
        var version = Assert.Single(Assert.Single(await app.PlaceOf(job.Job).ComputersAsync(isOnlyThis: true, default)).Versions).Id;
        var names = (await new RestoreService(app, job.Job).ListAsync(version, ComputerPaths.ToBackup(client), default)).Select(item => item.Name).ToList();
        Assert.Contains("settings.json", names);
        Assert.DoesNotContain("keys", names);
        Assert.Empty(job.Job.Excluded);
    }

    [Fact]
    public async Task What_was_interrupted_goes_on_after_a_restart()
    {
        WriteSecret();
        for (var number = 0; number < 30; number++) Write($"ordner {number}/bild.bin", 4 << 20);
        string id;
        using (var app = Start())
        {
            await using var backups = new Backups(app, _time, isAutomatic: false);
            var job = backups.Save(Encrypted(app));
            id = job.Id;
            job.Start();
            for (var round = 0; round < 6000 && job.Status.Progress?.Details is not { SentBytes: > 0 }; round++) await Task.Delay(5);
        }
        Assert.Empty(Readable(_drive));
        using var again = Start();
        var runId = again.StateOf(id).Read().RunId;
        Assert.NotEmpty(runId);
        await using var later = new Backups(again, _time, isAutomatic: false);
        var result = await new BackupService(again, later.Jobs[0].Job).RunAsync(null, default);
        Assert.Equal((runId, 31L), (result.Details!.Snapshot.RunId, result.Details.Snapshot.Stats.Files));
        Assert.Equal(Hashes(_data), await RestoreAsync(again, later.Jobs[0].Job, Assert.Single((await again.PlaceOf(later.Jobs[0].Job).ComputersAsync(true, default))[0].Versions).Id));
    }

    [Fact]
    public async Task A_readable_target_stays_readable_and_all_jobs_there_share_one_key()
    {
        WriteSecret();
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var readable = backups.Save(Job);
        BackupJob again = Job with { Name = "Zweite" };
        Assert.Equal(new TargetLook(true, "", false), await new FolderPlace(app, again).LookAsync(default));
        Assert.Throws<ArgumentException>(() => backups.Save(Encrypted(app) with { Name = "Zweite" }));
        Assert.Throws<ArgumentException>(() => backups.Save(readable.Job with { KeyId = _key.Id }));
        await RunAsync(readable);
        // Also when no job is left that says so.
        await backups.RemoveAsync(readable.Id);
        Assert.Equal(new TargetLook(true, "", false), await new FolderPlace(app, again).LookAsync(default));
        var before = Everything();
        var wrong = backups.Save(Encrypted(app));
        Assert.Equal(JobState.Failed, (await RunAsync(wrong)).State);
        Assert.Equal(before, Everything());
        await backups.RemoveAsync(wrong.Id);

        var drive = Directory.CreateDirectory(Path.Combine(_root, "zweite platte")).FullName;
        var first = backups.Save(Encrypted(app) with { Target = drive });
        var second = new BackupJob { Target = drive + Path.DirectorySeparatorChar, Folders = [_data], Name = "Zweite" };
        var look = await new FolderPlace(app, second).LookAsync(default);
        Assert.Equal(new TargetLook(true, _key.Id, false), look);
        Assert.Throws<ArgumentException>(() => backups.Save(second));
        Assert.Throws<ArgumentException>(() => backups.Save(first.Job with { KeyId = "" }));
        var saved = backups.Save(second with { KeyId = look.KeyId });
        Assert.Equal((JobState.Ready, JobState.Ready), ((await RunAsync(first)).State, (await RunAsync(saved)).State));
        Assert.Single(Directory.GetDirectories(Path.Combine(drive, "MatBu")));
        // A key that nobody has must not begin anything.
        Assert.Throws<KeyMissingException>(() => backups.Save(new BackupJob { Target = _root, Folders = [_data], KeyId = RepositoryKey.Create().Id }));
    }

    [Fact]
    public async Task Whoever_can_write_at_the_target_does_not_get_readable_backups_by_exchanging_its_description()
    {
        WriteSecret();
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var job = backups.Save(Encrypted(app));
        await RunAsync(job);
        var file = Path.Combine(Repository, "repository.json");
        var (genuine, exchanged) = (File.ReadAllText(file), JsonNode.Parse(File.ReadAllText(file))!.AsObject());
        exchanged.Remove("encryption");
        (exchanged["formatVersion"], exchanged["minReaderVersion"]) = (1, 1);
        File.WriteAllText(file, exchanged.ToJsonString());
        Assert.Equal(JobState.Failed, (await RunAsync(job)).State);
        Assert.Empty(Readable(_drive));

        // Nor with a key that is not one: it would become a path or a command.
        (exchanged["formatVersion"], exchanged["minReaderVersion"]) = (2, 2);
        exchanged["encryption"] = JsonNode.Parse(genuine)!["encryption"]!.DeepClone();
        exchanged["encryption"]!["keyId"] = "../../settings";
        File.WriteAllText(file, exchanged.ToJsonString());
        Assert.Equal(JobState.Failed, (await RunAsync(job)).State);
        Assert.Null(app.Keys.Find("../../settings"));

        File.WriteAllText(file, genuine);
        Assert.Equal((JobState.Ready, ""), await RunAsync(job) is var status ? (status.State, status.Reason) : default);
    }

    [Fact]
    public async Task A_target_that_was_removed_goes_on_with_its_key_which_is_never_forgotten()
    {
        WriteSecret();
        using var app = Start();
        await using var backups = new Backups(app, _time, isAutomatic: false);
        var job = backups.Save(Encrypted(app));
        await RunAsync(job);
        await backups.RemoveAsync(job.Id);
        using var restarted = Start();
        Assert.Equal(_key, restarted.Keys.Find(_key.Id));
        var look = await new FolderPlace(app, Job).LookAsync(default);
        Assert.Equal(new TargetLook(true, _key.Id, false), look);
        Assert.Equal(JobState.Ready, (await RunAsync(backups.Save(Job with { KeyId = look.KeyId }))).State);
        Assert.Equal(2, (await app.PlaceOf(backups.Jobs[0].Job).ComputersAsync(false, default)).Sum(item => item.Versions.Count));
        Assert.Single(Directory.GetDirectories(Path.Combine(_drive, "MatBu")));
    }

    [Fact]
    public void The_key_lies_protected_on_this_computer_and_a_saved_file_is_understood()
    {
        using var app = Start();
        app.Keys.Save(_key);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(_root, "client", "keys")));
        if (OperatingSystem.IsWindows()) Assert.DoesNotContain(_key.ToRecoveryText()[..12], Encoding.UTF8.GetString(File.ReadAllBytes(file)));
        else Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        Assert.Equal(_key, KeyStore.Parse(KeyStore.ToFile(_key, "Platte\nmit Umbruch")));
        // What does not belong to its name is no key.
        var other = RepositoryKey.Create().Id;
        File.Copy(file, Path.Combine(_root, "client", "keys", other));
        using var again = Start();
        Assert.Equal((_key, null), (again.Keys.Find(_key.Id), again.Keys.Find(other)));
    }
}
