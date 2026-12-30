using MatBu.Services.Repository;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;

namespace MatBuDesktop.Core.Business;

public sealed record PlaceStatus(long UsedBytes, long LimitBytes = 0, long? FreeBytes = null, string Obstacle = "", DateTimeOffset? LastBackup = null);

/// <summary>What was opened at the target for one run or one version.</summary>
/// <param name="state">"running", or how the run ended before.</param>
public sealed class PlaceRun(string state, string group = "", IRepositorySession? session = null, FolderLease? lease = null) : IAsyncDisposable
{
    private int _isEnded;
    public string State => state;
    /// <summary>The group of a run, or the version that is read.</summary>
    public string Group => group;
    public IRepositorySession? Session => session;
    public FolderLease? Lease => lease;

    public ValueTask EndSessionAsync() => session is not null && Interlocked.Exchange(ref _isEnded, 1) == 0 ? session.DisposeAsync() : ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        try { await EndSessionAsync(); }
        finally { if (lease is not null) await lease.DisposeAsync(); }
    }
}

/// <summary>Where the versions of a job lie: at a MatBu or in a folder. Everything above does not care which.</summary>
public abstract class BackupPlace
{
    public abstract Task<PlaceRun> StartAsync(string runId, TimeSpan patience, CancellationToken cancellationToken);
    /// <returns>True when somebody has cancelled the run at the other end.</returns>
    public virtual Task<bool> ReportAsync(string runId, RunProgress progress, CancellationToken cancellationToken) => Task.FromResult(false);
    /// <param name="run">Null when it could not even be opened.</param>
    public virtual Task FinishAsync(PlaceRun? run, string runId, RunEnd end, SnapshotRunResult? result, CancellationToken cancellationToken) => Task.CompletedTask;
    /// <param name="isOnlyThis">Only the versions of this job.</param>
    public abstract Task<IReadOnlyList<Computer>> ComputersAsync(bool isOnlyThis, CancellationToken cancellationToken);
    /// <summary>The version in <see cref="PlaceRun.Group"/>.</summary>
    public abstract Task<PlaceRun> OpenVersionAsync(string version, TimeSpan patience, CancellationToken cancellationToken);
    public abstract Task<PlaceStatus> StatusAsync(CancellationToken cancellationToken);
}

/// <summary>The connected MatBu.</summary>
public sealed class ServerPlace(MatBuApp app) : BackupPlace
{
    public override async Task<PlaceRun> StartAsync(string runId, TimeSpan patience, CancellationToken cancellationToken)
    {
        var client = app.Client();
        var start = await client.StartRunAsync(runId, cancellationToken);
        return start.State == "running" ? new PlaceRun(start.State, start.Group, await client.OpenSessionAsync(start.SessionId, patience, cancellationToken)) : new PlaceRun(start.State);
    }

    public override Task<bool> ReportAsync(string runId, RunProgress progress, CancellationToken cancellationToken) => app.Client().ReportAsync(runId, progress, cancellationToken);
    public override async Task FinishAsync(PlaceRun? run, string runId, RunEnd end, SnapshotRunResult? result, CancellationToken cancellationToken)
    {
        if (run is not null) await run.EndSessionAsync();
        await app.Client().FinishAsync(runId, end, cancellationToken);
    }
    public override async Task<IReadOnlyList<Computer>> ComputersAsync(bool isOnlyThis, CancellationToken cancellationToken) => [.. (await app.Client().ComputersAsync(cancellationToken)).Where(item => item.IsThis || !isOnlyThis)];

    public override async Task<PlaceRun> OpenVersionAsync(string version, TimeSpan patience, CancellationToken cancellationToken)
    {
        var client = app.Client();
        var (sessionId, versionId) = await client.OpenVersionAsync(version, cancellationToken);
        return new PlaceRun("running", versionId, await client.OpenSessionAsync(sessionId, patience, cancellationToken));
    }

    public override async Task<PlaceStatus> StatusAsync(CancellationToken cancellationToken)
    {
        var status = await app.Client().HelloAsync(app.Describe(), cancellationToken);
        return new PlaceStatus(status.UsedBytes, status.LimitBytes, null, status.Obstacle ?? "", status.LastBackup);
    }
}

/// <summary>
/// A folder, a drive or a share: "MatBu/[computer]" inside of it is a repository like the one of a MatBu, kept by this program. Every computer has its own, so two never
/// write into the same one; what belongs to another computer, or to this one before it was set up anew, can be read and is never taken over.
/// </summary>
public sealed class FolderPlace(MatBuApp app, BackupJob job) : BackupPlace
{
    internal const string Folder = "MatBu";
    /// <summary>With one backup a day everything has been read again after two months.</summary>
    private const int CheckPart = 60;
    private static readonly TimeSpan TidyEvery = TimeSpan.FromHours(20);
    private readonly ILogger _logger = app.LogFor<FolderPlace>();
    private string Root => Path.Combine(job.Target, Folder);

    /// <summary>Whoever chooses the folder "MatBu" itself or one inside of it means the one around it.</summary>
    public static string TargetOf(string folder)
    {
        for (var at = Path.GetFullPath(folder); at is not null; at = Path.GetDirectoryName(at))
            if (Path.GetFileName(at) == Folder && Directory.Exists(at) && Directory.EnumerateDirectories(at).Any(inner => File.Exists(Path.Combine(inner, "repository.json")))) return Path.GetDirectoryName(at) ?? folder;
        return Path.GetFullPath(folder);
    }
    private string Group => "job/" + job.Id;

    /// <summary>
    /// What is there already under the name of this computer, before a target is added. It settles whether the target is encrypted: readable backups stay readable, and next to encrypted ones no
    /// readable ones begin by accident.
    /// </summary>
    public async Task<TargetLook> LookAsync(CancellationToken cancellationToken)
    {
        // Another job of this computer for the same place shares its backups, also when it has not run yet.
        if (app.Settings.Read().Jobs.FirstOrDefault(other => other.Id != job.Id && other.IsSamePlace(job)) is { } other)
            return other.IsEncrypted && app.Keys.Find(other.KeyId) is null ? new TargetLook(false, "", IsLocked: true) : new TargetLook(true, other.KeyId, false);
        if (!Directory.Exists(job.Target)) return new TargetLook(false, "", false);
        var own = await FindOwnAsync(cancellationToken);
        return own.Description is { } found ? new TargetLook(true, found.Encryption?.KeyId ?? "", false) : new TargetLook(false, own.EarlierKeyId, own.IsLocked && own.EarlierKeyId.Length == 0);
    }

    /// <summary>Keeps the key for good when something here is encrypted with it.</summary>
    /// <param name="text">What a person has typed or a saved file holds.</param>
    /// <param name="isOnlyThis">Only the key of this job, if it has one: with that of another computer there it would stay locked.</param>
    public async Task UnlockAsync(string text, bool isOnlyThis, CancellationToken cancellationToken)
    {
        var key = KeyStore.Parse(text);
        if (key.Id != job.KeyId)
        {
            if (!await HasKeyIdAsync(key.Id, cancellationToken)) throw new ArgumentException(T("Dieser Schlüssel gehört zu anderen Sicherungen.", "This key belongs to other backups."));
            if (isOnlyThis && job.IsEncrypted) throw new ArgumentException(T("Dieser Schlüssel gehört zu den Sicherungen eines anderen Computers.", "This key belongs to the backups of another computer."));
        }
        app.Keys.Save(key);
    }

    /// <summary>For a target that is being added: the key has to be that of this computer's backups. One of another computer there would let new ones begin as if nothing were locked.</summary>
    public async Task<TargetLook> UnlockOwnAsync(string text, CancellationToken cancellationToken)
    {
        await UnlockAsync(text, isOnlyThis: false, cancellationToken);
        var look = await LookAsync(cancellationToken);
        return !look.IsLocked ? look : throw new ArgumentException(string.Format(T("Dieser Schlüssel gehört nicht zu den Sicherungen von „{0}“.", "This key does not belong to the backups of “{0}”."), MatBuApp.ComputerName));
    }

    private async Task<bool> HasKeyIdAsync(string keyId, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(job.Target)) throw new PlaceMissingException(job.Target);
        if (!Directory.Exists(Root)) return false;
        foreach (var folder in Directory.GetDirectories(Root))
        {
            try { if ((await RepositoryEngine.DescribeAsync(new LocalRepositoryStorage(Root, Path.GetFileName(folder)), cancellationToken))?.Encryption?.KeyId == keyId) return true; }
            catch (RepositoryException) { /* another one may fit */ }
        }
        return false;
    }

    public override async Task<PlaceRun> StartAsync(string runId, TimeSpan patience, CancellationToken cancellationToken)
    {
        var lease = await OpenOwnAsync(mayCreate: true, cancellationToken);
        try
        {
            return new PlaceRun("running", Group, await lease.Engine.OpenSessionAsync(new SessionRequest { Purpose = SessionPurpose.Backup, Group = Group, RunId = runId }, cancellationToken), lease);
        }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    /// <summary>What a MatBu does at night happens here after a backup, at most once a day: old versions go, room is freed, a part of what lies there is read and compared.</summary>
    public override async Task FinishAsync(PlaceRun? run, string runId, RunEnd end, SnapshotRunResult? result, CancellationToken cancellationToken)
    {
        if (result is null || run?.Lease is not { } lease) return;
        await run.EndSessionAsync();
        var state = app.StateOf(job.Id);
        if (result.SourceShrank) state.Update(item => item with { IsHeld = true });
        try
        {
            await using var session = await lease.Engine.OpenSessionAsync(new SessionRequest { Purpose = SessionPurpose.Manage }, cancellationToken);
            var isDoubtful = state.Read().IsDoubtful;
            if (isDoubtful || state.Read().LastTidied is not { } last || app.Time.GetUtcNow() - last > TidyEvery)
            {
                var rules = new Dictionary<string, RetentionRule>();
                if (job.KeepDays > 0) rules[Group] = new RetentionRule(job.KeepDays, Math.Max(1, job.KeepAtLeast)) { Hold = state.Read().IsHeld };
                var done = await session.MaintainAsync(new MaintenanceRequest { Retention = rules, Cleanup = true, CheckPart = isDoubtful ? 1 : CheckPart }, cancellationToken);
                _logger.LogInformation("Tidied {Target}: {Versions} versions deleted, {Bytes} bytes freed, {Damaged} of {Checked} packs damaged", job.Target, done.DeletedVersions, done.FreedBytes, done.DamagedPacks, done.CheckedPacks);
                state.Update(item => item with { LastTidied = app.Time.GetUtcNow(), IsDoubtful = false });
            }
            // This run may have healed what was damaged.
            else if ((await session.GetStatusAsync(cancellationToken)).DamagedSnapshots > 0) await session.MaintainAsync(new MaintenanceRequest(), cancellationToken);
            var now = await session.GetStatusAsync(cancellationToken);
            // Of an older version a part may be gone for good; what counts is that the last one is whole.
            var newest = now.DamagedSnapshots == 0 ? null : (await session.ListSnapshotsAsync(Group, cancellationToken)).MaxBy(item => item.CreatedUtc);
            state.Update(item => item with { UsedBytes = now.StoredBytes, IsDamaged = newest is { State: not SnapshotState.Ok } });
        }
        // The version is safe; tidying is tried again after the next one.
        catch (Exception exception) when (exception is RepositoryException or IOException or UnauthorizedAccessException) { _logger.LogWarning("Not tidied: {Reason}", exception.Message); }
    }

    public override async Task<IReadOnlyList<Computer>> ComputersAsync(bool isOnlyThis, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(job.Target)) throw new PlaceMissingException(job.Target);
        var found = new List<Computer>();
        if (!Directory.Exists(Root)) return found;
        var own = app.StateOf(job.Id).Read().RepositoryFolder;
        foreach (var name in Directory.GetDirectories(Root).Select(folder => Path.GetFileName(folder)!).Where(name => (name == own || !isOnlyThis) && File.Exists(Path.Combine(Root, name, "repository.json"))))
        {
            try
            {
                await using var lease = name == own ? await OpenOwnAsync(mayCreate: false, cancellationToken) : await app.Repositories.OpenAsync(Root, name, "", null, isReadOnly: true, mayCreate: false, cancellationToken);
                await using var session = await lease.Engine.OpenSessionAsync(new SessionRequest { Purpose = SessionPurpose.Read }, cancellationToken);
                foreach (var group in (await session.ListSnapshotsAsync(isOnlyThis ? Group : null, cancellationToken)).Where(item => !item.IsUnreadable && item.Kind == SnapshotDocument.FilesKind).GroupBy(item => item.Group))
                {
                    var versions = group.OrderByDescending(item => item.CreatedUtc).ToList();
                    found.Add(new Computer(name + "/" + group.Key, versions[0].Name.Length > 0 ? versions[0].Name : name, "", name == own && group.Key == Group,
                        [.. versions.Select(item => new BackupVersion(name + "/" + item.Id, item.CreatedUtc, item.Stats.Bytes, item.Stats.StoredBytes, item.Stats.Warnings, item.State != SnapshotState.Ok))]));
                }
            }
            // Its key can still be entered.
            catch (KeyMissingException) when (!isOnlyThis) { found.Add(new Computer(name, name, "", name == own, []) { IsLocked = true }); }
            catch (RepositoryException exception) when (exception is not KeyMissingException) { _logger.LogWarning("The backups in {Name} cannot be read: {Reason}", name, exception.Message); }
        }
        return found;
    }

    public override async Task<PlaceRun> OpenVersionAsync(string version, TimeSpan patience, CancellationToken cancellationToken)
    {
        if (version.Split('/') is not [var name, var id]) throw new ArgumentException(T("Diese Version gibt es nicht.", "There is no such version."));
        var isOwn = name == app.StateOf(job.Id).Read().RepositoryFolder;
        var lease = isOwn ? await OpenOwnAsync(mayCreate: false, cancellationToken) : await app.Repositories.OpenAsync(Root, name, "", null, isReadOnly: true, mayCreate: false, cancellationToken);
        try { return new PlaceRun("running", id, await lease.Engine.OpenSessionAsync(new SessionRequest { Purpose = SessionPurpose.Read, SnapshotId = id }, cancellationToken), lease); }
        catch
        {
            await lease.DisposeAsync();
            throw;
        }
    }

    public override Task<PlaceStatus> StatusAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(job.Target)) throw new PlaceMissingException(job.Target);
        if (job.IsEncrypted && app.Keys.Find(job.KeyId) is null) throw new KeyMissingException(job.Target, app.Keys.IsLocked(job.KeyId));
        // Known since the last run: only for a number the repository is not opened.
        return Task.FromResult(new PlaceStatus(app.StateOf(job.Id).Read().UsedBytes, 0, FolderSpace.Of(job.Target)?.FreeBytes));
    }

    /// <summary>The repository of this computer. The first time it looks for a free name; from then on it wants exactly that one.</summary>
    private async Task<FolderLease> OpenOwnAsync(bool mayCreate, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(job.Target)) throw new PlaceMissingException(job.Target);
        var state = app.StateOf(job.Id);
        if (state.Read() is { RepositoryId.Length: > 0 } known) return await app.Repositories.OpenAsync(Root, known.RepositoryFolder, known.RepositoryId, job.KeyId, isReadOnly: false, mayCreate: false, cancellationToken);
        if (!mayCreate) throw new RepositoryException(T("Hier liegt noch keine Sicherung.", "There is no backup here yet."));
        var own = await FindOwnAsync(cancellationToken);
        // The target was away when it was added, or an earlier version has added it. Readable ones that are there already go on.
        if (own.Description is null && !job.IsEncrypted && (own.IsLocked || own.EarlierKeyId.Length > 0)) throw new RepositoryKeyException(string.Format(
            T("In „{0}“ liegen verschlüsselte Sicherungen dieses Computers. Entferne dieses Ziel und lege es verschlüsselt neu an.", "“{0}” holds encrypted backups of this computer. Remove this target and add it anew with encryption."), job.Target), own.EarlierKeyId);
        var lease = await app.Repositories.OpenAsync(Root, own.Name, own.Description?.Id ?? "", job.KeyId, isReadOnly: false, mayCreate: true, cancellationToken);
        state.Update(item => item with { RepositoryId = lease.Engine.RepositoryId, RepositoryFolder = own.Name });
        return lease;
    }

    /// <param name="Description">Null: nothing is there yet under this name.</param>
    /// <param name="EarlierKeyId">The key of backups under the same name that another installation has made, for example before the computer was set up anew.</param>
    /// <param name="IsLocked">Some with this name are encrypted and nobody can say whose they are.</param>
    private sealed record Own(string Name, RepositoryDescription? Description, string EarlierKeyId, bool IsLocked);

    /// <summary>The first repository with the name of this computer that this installation has written, or else the first name that is free.</summary>
    private async Task<Own> FindOwnAsync(CancellationToken cancellationToken)
    {
        var computer = string.Concat(MatBuApp.ComputerName.Select(letter => char.IsLetterOrDigit(letter) || letter is '-' or '_' ? letter : '-'));
        var (earlier, isLocked) = ("", false);
        for (var number = 1; ; number++)
        {
            var name = number == 1 ? computer : $"{computer}-{number}";
            IRepositoryStorage storage = new LocalRepositoryStorage(Root, name);
            if (await RepositoryEngine.DescribeAsync(storage, cancellationToken) is not { } description) return new Own(name, null, earlier, isLocked);
            if (description.Encryption is { } encryption)
            {
                if (app.Keys.Find(encryption.KeyId) is not { } key)
                {
                    isLocked = true;
                    continue;
                }
                storage = new EncryptedRepositoryStorage(storage, key);
            }
            if (await LastWriterAsync(storage, cancellationToken) is not { } writer || writer == app.Repositories.InstanceId) return new Own(name, description, earlier, isLocked);
            if (description.Encryption is not null) earlier = description.Encryption.KeyId;
        }
    }

    /// <summary>The installation that has opened a repository last (docs/REPOSITORY-FORMAT.md of MatBu); null when nobody has. Nothing is written for it.</summary>
    private static async Task<string?> LastWriterAsync(IRepositoryStorage storage, CancellationToken cancellationToken)
    {
        foreach (var entry in (await storage.ListAsync("owner", cancellationToken)).Where(entry => !entry.IsFolder).OrderByDescending(entry => entry.Name, StringComparer.Ordinal))
        {
            try { if (await storage.ReadFileAsync("owner/" + entry.Name, 64 * 1024, cancellationToken) is { } file) return RepositoryJson.FromBytes<RepositoryOwner>(file).InstanceId; }
            catch (Exception exception) when (exception is System.Text.Json.JsonException or InvalidDataException) { /* damaged; the one before it says the same */ }
        }
        return null;
    }
}

/// <summary>What lies at a target under the name of this computer.</summary>
/// <param name="IsUsed">This installation has backups there, and the next one goes on with them.</param>
/// <param name="KeyId">The key they are encrypted with, or that of earlier ones, from before this computer was set up anew: an encrypted target stays one. Else empty.</param>
/// <param name="IsLocked">There are only encrypted ones whose key is missing here.</param>
public sealed record TargetLook(bool IsUsed, string KeyId, bool IsLocked);

/// <summary>The drive is not plugged in or the share is away. No fault, only a reason to wait.</summary>
public sealed class PlaceMissingException(string target, bool isOther = false) : RepositoryException(string.Format(isOther
    ? T("In „{0}“ liegt nicht mehr die bisherige Sicherung. Ist es das richtige Laufwerk? Sonst lege diese Sicherung neu an.", "“{0}” no longer holds the backups so far. Is it the right drive? If it is, set up this backup anew.")
    : T("„{0}“ ist gerade nicht da.", "“{0}” is not there right now."), target))
{
    /// <summary>Something is there, but not the backups so far.</summary>
    public bool IsOther => isOther;
}

/// <summary>The backups are encrypted and this computer does not have the key: another computer, or the place it was kept in is lost. A person can enter it.</summary>
/// <param name="isKeyringLocked">Linux: this computer has it, but in a closed keyring. The same goes for its token at a MatBu.</param>
public sealed class KeyMissingException(string target, bool isKeyringLocked = false) : RepositoryException(isKeyringLocked
    ? T("Der Schlüsselbund ist gesperrt. Starte MatBu neu und gib sein Kennwort ein.", "The keyring is locked. Restart MatBu and enter its password.")
    : string.Format(T("Die Sicherungen in „{0}“ sind verschlüsselt. Gib den Wiederherstellungsschlüssel ein.", "The backups in “{0}” are encrypted. Enter the recovery key."), target))
{
    public bool IsKeyringLocked => isKeyringLocked;
}

/// <summary>An open repository in a folder. When the last one lets go it is closed, so a drive can be unplugged.</summary>
public sealed class FolderLease(RepositoryEngine engine, Func<ValueTask> release) : IAsyncDisposable
{
    private int _isReleased;
    public RepositoryEngine Engine => engine;
    public ValueTask DisposeAsync() => Interlocked.Exchange(ref _isReleased, 1) == 0 ? release() : ValueTask.CompletedTask;
}

/// <summary>One engine per repository, shared by everything in this program that needs it at the same time.</summary>
public sealed class FolderRepositories(string dataFolder, KeyStore keys, ILoggerFactory logs, TimeProvider time)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Opened> _open = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="keyId">What it has to be encrypted with, empty = readable: whoever can write at the target must not get readable backups by exchanging its description. Null: as it says itself.</param>
    public async Task<FolderLease> OpenAsync(string root, string name, string expectedId, string? keyId, bool isReadOnly, bool mayCreate, CancellationToken cancellationToken)
    {
        var key = $"{Path.GetFullPath(Path.Combine(root, name))}|{isReadOnly}";
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_open.TryGetValue(key, out var opened)) _open[key] = opened = new Opened(await OpenEngineAsync(root, name, expectedId, keyId, isReadOnly, mayCreate, cancellationToken));
            else if (expectedId.Length > 0 && opened.Engine.RepositoryId != expectedId) throw new PlaceMissingException(root);
            else RequireKey(opened.Engine.Description, keyId, root);
            opened.Users++;
            return new FolderLease(opened.Engine, () => ReleaseAsync(key, opened));
        }
        finally { _gate.Release(); }
    }

    private async ValueTask ReleaseAsync(string key, Opened opened)
    {
        await _gate.WaitAsync();
        try
        {
            if (--opened.Users > 0) return;
            _open.Remove(key);
            await opened.Engine.DisposeAsync();
        }
        finally { _gate.Release(); }
    }

    private static string TargetOf(string root) => Path.GetDirectoryName(root) ?? root;

    private static void RequireKey(RepositoryDescription description, string? keyId, string root)
    {
        var found = description.Encryption?.KeyId ?? "";
        if (keyId is null || keyId == found) return;
        throw new RepositoryKeyException(string.Format(found.Length == 0
            ? T("In „{0}“ liegen lesbare Sicherungen. Verschlüsselt geht es nur an einem anderen Ziel.", "“{0}” holds readable backups. Encrypted ones need another target.")
            : T("In „{0}“ liegen Sicherungen mit einem anderen Schlüssel. Lege dieses Ziel neu an.", "“{0}” holds backups with another key. Add this target anew."), TargetOf(root)), found);
    }

    private async Task<RepositoryEngine> OpenEngineAsync(string root, string name, string expectedId, string? keyId, bool isReadOnly, bool mayCreate, CancellationToken cancellationToken)
    {
        var storage = new LocalRepositoryStorage(root, name);
        var description = await RepositoryEngine.DescribeAsync(storage, cancellationToken);
        // Another drive with the same letter, or an empty folder where a share should be: never begin anew there.
        if (expectedId.Length > 0 && description?.Id != expectedId) throw new PlaceMissingException(TargetOf(root), isOther: true);
        if (description is null && !mayCreate) throw new RepositoryNotFoundException(T("Hier liegt keine Sicherung.", "There is no backup here."));
        if (description is not null) RequireKey(description, keyId, root);
        keyId ??= description?.Encryption?.KeyId ?? "";
        // Before anything is written.
        var key = keyId.Length == 0 ? null : keys.Find(keyId) ?? throw new KeyMissingException(TargetOf(root), keys.IsLocked(keyId));
        if (description is null)
        {
            Directory.CreateDirectory(root);
            description = await RepositoryEngine.CreateAsync(storage, name, time.GetUtcNow(), cancellationToken, key);
        }
        return await RepositoryEngine.OpenAsync(storage, description, new RepositoryOptions
        {
            DataFolder = Path.Combine(dataFolder, "repositories", description.Id + (isReadOnly ? "-read" : "")), InstanceId = InstanceId, InstanceName = MatBuApp.ComputerName, Name = name, ReadOnly = isReadOnly, AllowCreate = mayCreate, Key = key, Clock = time,
            // The run itself waits as long as it takes and says so.
            Patience = TimeSpan.FromSeconds(30)
        }, logs.CreateLogger<RepositoryEngine>(), cancellationToken);
    }

    /// <summary>Who writes, made once for this installation.</summary>
    internal string InstanceId
    {
        get
        {
            var file = Path.Combine(dataFolder, "instance");
            if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: 32 } id) return id;
            Directory.CreateDirectory(dataFolder);
            File.WriteAllText(file, id = Guid.NewGuid().ToString("N"));
            return id;
        }
    }

    private sealed class Opened(RepositoryEngine engine)
    {
        public RepositoryEngine Engine => engine;
        public int Users { get; set; }
    }
}
