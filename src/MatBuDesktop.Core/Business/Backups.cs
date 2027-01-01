using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using Microsoft.Extensions.Logging;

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
        (_app, _time) = (app, time ?? app.Time);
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
        if (job.IsLocal && job.Folders.Any(folder => ComputerPaths.IsInside(folder, Path.Combine(job.Target, FolderPlace.Folder)))) throw new ArgumentException(T("Das Ziel der Sicherung kann nicht selbst gesichert werden.", "The target of the backup cannot be backed up itself."));
        RequireEncryption(job);
        if (!job.IsLocal && OfServer is { } other && other.Id != job.Id) throw new ArgumentException(T("Auf dieses MatBu wird schon gesichert.", "There already is a backup to this MatBu."));
        _app.Settings.Update(settings => settings with { Jobs = settings.Jobs.Any(item => item.Id == job.Id) ? [.. settings.Jobs.Select(item => item.Id == job.Id ? job : item)] : [.. settings.Jobs, job] });
        if (Find(job.Id) is not { } known) _jobs = [.. _jobs, known = Watch(job.Id)];
        Changed?.Invoke();
        return known;
    }

    /// <summary>Whether a target is encrypted is settled when it is added, and all jobs of this computer there share its backups.</summary>
    private void RequireEncryption(BackupJob job)
    {
        if (Find(job.Id) is { } before)
        {
            if (before.Job.KeyId != job.KeyId) throw new ArgumentException(T("Die Verschlüsselung eines Ziels lässt sich nicht ändern.", "The encryption of a target cannot be changed."));
            return;
        }
        if (!job.IsLocal && job.IsEncrypted) throw new ArgumentException(T("Dort verschlüsselt der Server.", "The server encrypts there."));
        if (_jobs.Select(item => item.Job).FirstOrDefault(item => item.IsSamePlace(job)) is { } same && same.KeyId != job.KeyId)
            throw new ArgumentException(string.Format(same.IsEncrypted
                ? T("Auf dieses Ziel sichert „{0}“ schon verschlüsselt, mit einem anderen Schlüssel.", "“{0}” already backs up to this target encrypted, with another key.")
                : T("Auf dieses Ziel sichert „{0}“ schon unverschlüsselt.", "“{0}” already backs up to this target without encryption."), same.Name));
        if (job.IsEncrypted && _app.Keys.Find(job.KeyId) is null) throw new KeyMissingException(job.Target, _app.Keys.IsLocked(job.KeyId));
    }

    /// <summary>The backups so far stay where they are, and so does the key of encrypted ones.</summary>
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
        if (target.StartsWith(@"\\", StringComparison.Ordinal) && target.Split('\\', StringSplitOptions.RemoveEmptyEntries) is [var server, .., var last]) return $"{last} ({server})";
        if (Path.GetFileName(Path.TrimEndingDirectorySeparator(target)) is { Length: > 0 } folder) return folder;
        try { return new DriveInfo(target).VolumeLabel is { Length: > 0 } label ? $"{label} ({target.TrimEnd('\\')})" : T("Laufwerk ", "Drive ") + target.TrimEnd('\\'); }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException) { return target; }
    }

    private JobBackup Watch(string id) => new(_app, id, _time, () => Changed?.Invoke(), _end.Token);

    private async Task RunClockAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), _time);
        try
        {
            await RefreshAsync(_end.Token);
            for (var round = 1; await timer.WaitForNextTickAsync(_end.Token); round++)
            {
                if (round % 45 == 0) await AskAgainAsync(_end.Token);
                await StartDueAsync();
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Only MatBu has news of its own, and the keyring of the system may have been locked when this program started; every other drive is left asleep.</summary>
    internal Task AskAgainAsync(CancellationToken cancellationToken) => Task.WhenAll(_jobs.Where(item => !item.Job.IsLocal || item.Status.State == JobState.Locked).Select(item => item.RefreshAsync(cancellationToken)));

    /// <summary>One at a time, for the sake of the disk; one that only waits for its connection holds up nobody.</summary>
    internal async Task StartDueAsync()
    {
        foreach (var job in _jobs)
        {
            try
            {
                if (_jobs.Any(item => item.Status.State == JobState.Running)) return;
                if (job.IsDue() && await job.IsThereAsync()) job.Start();
            }
            // A full disk must not end the clock: the next round tries again.
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { _app.LogFor<Backups>().LogError(exception, "A backup could not be started"); }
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
