using MatBu.Services.Repository;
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
                await using var lease = name == own ? await OpenOwnAsync(mayCreate: false, cancellationToken) : await app.Repositories.OpenAsync(Root, name, "", isReadOnly: true, mayCreate: false, cancellationToken);
                await using var session = await lease.Engine.OpenSessionAsync(new SessionRequest { Purpose = SessionPurpose.Read }, cancellationToken);
                foreach (var group in (await session.ListSnapshotsAsync(isOnlyThis ? Group : null, cancellationToken)).Where(item => !item.IsUnreadable && item.Kind == SnapshotDocument.FilesKind).GroupBy(item => item.Group))
                {
                    var versions = group.OrderByDescending(item => item.CreatedUtc).ToList();
                    found.Add(new Computer(name + "/" + group.Key, versions[0].Name.Length > 0 ? versions[0].Name : name, "", name == own && group.Key == Group,
                        [.. versions.Select(item => new BackupVersion(name + "/" + item.Id, item.CreatedUtc, item.Stats.Bytes, item.Stats.StoredBytes, item.Stats.Warnings, item.State != SnapshotState.Ok))]));
                }
            }
            catch (RepositoryException exception) { _logger.LogWarning("The backups in {Name} cannot be read: {Reason}", name, exception.Message); }
        }
        return found;
    }

    public override async Task<PlaceRun> OpenVersionAsync(string version, TimeSpan patience, CancellationToken cancellationToken)
    {
        if (version.Split('/') is not [var name, var id]) throw new ArgumentException(T("Diese Version gibt es nicht.", "There is no such version."));
        var isOwn = name == app.StateOf(job.Id).Read().RepositoryFolder;
        var lease = isOwn ? await OpenOwnAsync(mayCreate: false, cancellationToken) : await app.Repositories.OpenAsync(Root, name, "", isReadOnly: true, mayCreate: false, cancellationToken);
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
        long? free = null;
        try { free = new DriveInfo(Path.GetFullPath(job.Target)).AvailableFreeSpace; }
        // A share without a letter.
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException) { }
        // Known since the last run: only for a number the repository is not opened.
        return Task.FromResult(new PlaceStatus(app.StateOf(job.Id).Read().UsedBytes, 0, free));
    }

    /// <summary>The repository of this computer. The first time it looks for a free name; from then on it wants exactly that one.</summary>
    private async Task<FolderLease> OpenOwnAsync(bool mayCreate, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(job.Target)) throw new PlaceMissingException(job.Target);
        var state = app.StateOf(job.Id);
        if (state.Read() is { RepositoryId.Length: > 0 } known) return await app.Repositories.OpenAsync(Root, known.RepositoryFolder, known.RepositoryId, isReadOnly: false, mayCreate: false, cancellationToken);
        if (!mayCreate) throw new RepositoryException(T("Hier liegt noch keine Sicherung.", "There is no backup here yet."));
        var computer = string.Concat(Environment.MachineName.Split('.')[0].Select(letter => char.IsLetterOrDigit(letter) || letter is '-' or '_' ? letter : '-'));
        for (var number = 1; ; number++)
        {
            var name = number == 1 ? computer : $"{computer}-{number}";
            try
            {
                var lease = await app.Repositories.OpenAsync(Root, name, "", isReadOnly: false, mayCreate: true, cancellationToken);
                state.Update(item => item with { RepositoryId = lease.Engine.RepositoryId, RepositoryFolder = name });
                return lease;
            }
            catch (RepositoryOwnershipException) when (number < 50) { }
        }
    }
}

/// <summary>The drive is not plugged in or the share is away. No fault, only a reason to wait.</summary>
public sealed class PlaceMissingException(string target, bool isOther = false) : RepositoryException(string.Format(isOther
    ? T("In „{0}“ liegt nicht mehr die bisherige Sicherung. Ist es das richtige Laufwerk? Sonst lege diese Sicherung neu an.", "“{0}” no longer holds the backups so far. Is it the right drive? If it is, set up this backup anew.")
    : T("„{0}“ ist gerade nicht da.", "“{0}” is not there right now."), target))
{
    /// <summary>Something is there, but not the backups so far.</summary>
    public bool IsOther => isOther;
}

/// <summary>An open repository in a folder. When the last one lets go it is closed, so a drive can be unplugged.</summary>
public sealed class FolderLease(RepositoryEngine engine, Func<ValueTask> release) : IAsyncDisposable
{
    private int _isReleased;
    public RepositoryEngine Engine => engine;
    public ValueTask DisposeAsync() => Interlocked.Exchange(ref _isReleased, 1) == 0 ? release() : ValueTask.CompletedTask;
}

/// <summary>One engine per repository, shared by everything in this program that needs it at the same time.</summary>
public sealed class FolderRepositories(string dataFolder, ILoggerFactory logs, TimeProvider time)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Opened> _open = new(StringComparer.OrdinalIgnoreCase);

    public async Task<FolderLease> OpenAsync(string root, string name, string expectedId, bool isReadOnly, bool mayCreate, CancellationToken cancellationToken)
    {
        var key = $"{Path.GetFullPath(Path.Combine(root, name))}|{isReadOnly}";
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!_open.TryGetValue(key, out var opened)) _open[key] = opened = new Opened(await OpenEngineAsync(root, name, expectedId, isReadOnly, mayCreate, cancellationToken));
            else if (expectedId.Length > 0 && opened.Engine.RepositoryId != expectedId) throw new PlaceMissingException(root);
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

    private async Task<RepositoryEngine> OpenEngineAsync(string root, string name, string expectedId, bool isReadOnly, bool mayCreate, CancellationToken cancellationToken)
    {
        if (mayCreate) Directory.CreateDirectory(root);
        var storage = new LocalRepositoryStorage(root, name);
        var description = await RepositoryEngine.DescribeAsync(storage, cancellationToken);
        // Another drive with the same letter, or an empty folder where a share should be: never begin anew there.
        if (expectedId.Length > 0 && description?.Id != expectedId) throw new PlaceMissingException(Path.GetDirectoryName(root) ?? root, isOther: true);
        if (description is null && !mayCreate) throw new RepositoryNotFoundException(T("Hier liegt keine Sicherung.", "There is no backup here."));
        description ??= await RepositoryEngine.CreateAsync(storage, name, time.GetUtcNow(), cancellationToken);
        return await RepositoryEngine.OpenAsync(storage, description, new RepositoryOptions
        {
            DataFolder = Path.Combine(dataFolder, "repositories", description.Id + (isReadOnly ? "-read" : "")), InstanceId = InstanceId(), InstanceName = Environment.MachineName, Name = name, ReadOnly = isReadOnly, AllowCreate = mayCreate, Clock = time,
            // The run itself waits as long as it takes and says so.
            Patience = TimeSpan.FromSeconds(30)
        }, logs.CreateLogger<RepositoryEngine>(), cancellationToken);
    }

    /// <summary>Who writes, made once for this installation.</summary>
    private string InstanceId()
    {
        var file = Path.Combine(dataFolder, "instance");
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: 32 } id) return id;
        Directory.CreateDirectory(dataFolder);
        File.WriteAllText(file, id = Guid.NewGuid().ToString("N"));
        return id;
    }

    private sealed class Opened(RepositoryEngine engine)
    {
        public RepositoryEngine Engine => engine;
        public int Users { get; set; }
    }
}
