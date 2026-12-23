using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;

namespace MatBuDesktop.Core.Business;

/// <summary>All jobs of this computer and the clock that starts them, one after the other.</summary>
public sealed class Backups : IAsyncDisposable
{
    private readonly MatBuApp _app;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _end = new();
    private readonly Task _clock;
    private volatile JobBackup[] _jobs;

    public Backups(MatBuApp app, TimeProvider? time = null, bool isAutomatic = true)
    {
        (_app, _time) = (app, time ?? TimeProvider.System);
        _jobs = [.. app.Settings.Read().Jobs.Select(job => Watch(job.Id))];
        _clock = isAutomatic ? RunClockAsync() : Task.CompletedTask;
    }

    /// <summary>Something is different; comes from any thread.</summary>
    public event Action? Changed;

    public IReadOnlyList<JobBackup> Jobs => _jobs;
    public JobBackup? Find(string id) => _jobs.FirstOrDefault(item => item.Id == id);
    /// <summary>The job of the connected MatBu; there is one at most, because MatBu keeps one row of versions per computer.</summary>
    public JobBackup? OfServer => _jobs.FirstOrDefault(item => !item.Job.IsLocal);
    /// <summary>What matters most right now; null without a job.</summary>
    public JobStatus? Overall => _jobs.Select(item => item.Status).MinBy(status => status.State);

    /// <summary>Adds a job or changes it. From the next run on it counts.</summary>
    public JobBackup Save(BackupJob job)
    {
        if (job.Folders.Count == 0) throw new ArgumentException(T("Mindestens ein Ordner muss gewählt sein.", "At least one folder has to be chosen."));
        foreach (var folder in job.Folders) ComputerPaths.ToBackup(folder);
        var same = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        job = job with { Folders = [.. job.Folders.Select(Path.GetFullPath).Distinct(same)], EveryHours = Math.Clamp(job.EveryHours, 0, 24 * 7), Name = job.Name.Trim() is { Length: > 0 } name ? name : NameOf(job.Target) };
        if (job.IsLocal && job.Folders.Any(folder => IsInside(folder, Path.Combine(job.Target, FolderPlace.Folder), same))) throw new ArgumentException(T("Das Ziel der Sicherung kann nicht selbst gesichert werden.", "The target of the backup cannot be backed up itself."));
        if (!job.IsLocal && OfServer is { } other && other.Id != job.Id) throw new ArgumentException(T("Auf dieses MatBu wird schon gesichert.", "There already is a backup to this MatBu."));
        _app.Settings.Update(settings => settings with { Jobs = settings.Jobs.Any(item => item.Id == job.Id) ? [.. settings.Jobs.Select(item => item.Id == job.Id ? job : item)] : [.. settings.Jobs, job] });
        if (Find(job.Id) is not { } known) _jobs = [.. _jobs, known = Watch(job.Id)];
        Changed?.Invoke();
        return known;
    }

    /// <summary>The backups so far stay where they are.</summary>
    public async Task RemoveAsync(string id)
    {
        if (Find(id) is not { } job) return;
        await job.StopAsync();
        _jobs = [.. _jobs.Where(item => item != job)];
        _app.Settings.Update(settings => settings with { Jobs = [.. settings.Jobs.Where(item => item.Id != id)] });
        job.Forget();
        Changed?.Invoke();
    }

    public void StartAll() { foreach (var job in _jobs) job.Start(); }
    public Task PauseAllAsync() => Task.WhenAll(_jobs.Where(item => item.Status.IsBusy).Select(item => item.PauseAsync()));

    public async Task ConnectAsync(string server, Func<PairingStart, Task> show, CancellationToken cancellationToken)
    {
        await _app.ConnectAsync(server, show, cancellationToken);
        if (OfServer is { } job)
        {
            job.Forget();
            await job.RefreshAsync(cancellationToken);
        }
        Changed?.Invoke();
    }

    /// <summary>The job stays and says that it has no connection.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        if (OfServer is { } job) await job.StopAsync();
        await _app.DisconnectAsync(cancellationToken);
        OfServer?.Forget();
        Changed?.Invoke();
    }

    public Task RefreshAsync(CancellationToken cancellationToken) => Task.WhenAll(_jobs.Select(item => item.RefreshAsync(cancellationToken)));

    /// <summary>"E:\" is called like the drive, a folder or share like itself.</summary>
    public static string NameOf(string target)
    {
        if (target.Length == 0) return "MatBu";
        if (Path.GetFileName(Path.TrimEndingDirectorySeparator(target)) is { Length: > 0 } folder) return folder;
        try { return new DriveInfo(target).VolumeLabel is { Length: > 0 } label ? $"{label} ({target.TrimEnd('\\')})" : T("Laufwerk ", "Drive ") + target.TrimEnd('\\'); }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException) { return target; }
    }

    private JobBackup Watch(string id) => new(_app, id, _time, () => Changed?.Invoke(), _end.Token);

    private static bool IsInside(string path, string folder, StringComparer comparer)
    {
        for (var at = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); at is not null; at = Path.GetDirectoryName(at)) if (comparer.Equals(at, Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)))) return true;
        return false;
    }

    private async Task RunClockAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), _time);
        try
        {
            await RefreshAsync(_end.Token);
            for (var round = 1; await timer.WaitForNextTickAsync(_end.Token); round++)
            {
                // Only MatBu has news of its own; a drive is left asleep.
                if (round % 45 == 0 && OfServer is { } server) await server.RefreshAsync(_end.Token);
                await StartDueAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>One at a time, for the sake of the disk; one that only waits for its connection holds up nobody.</summary>
    internal async Task StartDueAsync()
    {
        foreach (var job in _jobs)
        {
            if (_jobs.Any(item => item.Status.State == JobState.Running)) return;
            if (job.IsDue() && await job.IsThereAsync()) job.Start();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _end.CancelAsync();
        try { await Task.WhenAll([_clock, .. _jobs.Select(item => item.StopAsync())]).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (TimeoutException) { }
        _end.Dispose();
    }
}
