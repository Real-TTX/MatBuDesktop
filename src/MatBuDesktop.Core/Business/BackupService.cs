using MatBu.Services.Repository;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;

namespace MatBuDesktop.Core.Business;

public enum BackupStage { Connecting, Running, Waiting }

/// <param name="Reason">Why it waits.</param>
public sealed record BackupProgress(BackupStage Stage, SnapshotProgress? Details = null, string Reason = "");

public enum BackupOutcome { Completed, Cancelled }

public sealed record BackupResult(BackupOutcome Outcome, SnapshotRunResult? Details = null, int InCloud = 0);

/// <summary>
/// One backup of this computer from the first to the last word. Whatever breaks on the way (the line, the server, the power), the run keeps its number and goes on
/// where it was; only what no waiting can heal ends it.
/// </summary>
public sealed class BackupService(MatBuApp app, BackupJob job)
{
    private readonly JsonFile<BackupState> _state = app.StateOf(job.Id);
    private readonly BackupPlace _place = app.PlaceOf(job);
    /// <summary>A target inside of a chosen folder is not backed up into itself, and the keys of this computer are never backed up.</summary>
    private readonly IReadOnlyList<string> _excluded = [.. job.Excluded, .. (job.IsLocal ? app.Keys.Folders.Append(Path.Combine(job.Target, FolderPlace.Folder)) : app.Keys.Folders).Where(own => job.Folders.Any(folder => ComputerPaths.IsInside(own, folder)))];
    private static readonly TimeSpan ReportEvery = TimeSpan.FromSeconds(5);
    private readonly ILogger _logger = app.LogFor<BackupService>();
    private readonly SourceBackup _backup = new(new SnapshotBuilder(app.LogFor<SnapshotBuilder>()), app.Paths.DataFolder, MatBuApp.ComputerName, app.Version);

    /// <summary>How long a request is repeated before the run starts a new session, and the longest pause between two attempts.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan LongestPause { get; init; } = TimeSpan.FromMinutes(1);

    public async Task<BackupResult> RunAsync(IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        // Two at once would take the connection away from each other, again and again.
        using var only = Lock();
        // Written down before the first word to the server: after a power cut it is the same run.
        var runId = _state.Update(state => state.RunId.Length > 0 ? state : state with { RunId = Guid.NewGuid().ToString("N") }).RunId;
        var pause = TimeSpan.FromSeconds(2);
        while (true)
        {
            progress?.Report(new BackupProgress(BackupStage.Connecting));
            try
            {
                var result = await TryAsync(runId, progress, () => pause = TimeSpan.FromSeconds(2), cancellationToken);
                _state.Update(state => state with { RunId = "", LastError = "", LastBackup = result.Outcome == BackupOutcome.Completed ? app.Time.GetUtcNow() : state.LastBackup });
                return result;
            }
            // The run stays open and goes on when the drive or the key is back; nobody has to wait for it here.
            catch (Exception exception) when (exception is PlaceMissingException or KeyMissingException) { throw; }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsTemporary(exception))
            {
                _logger.LogWarning("Run {Run} waits: {Reason}", runId, exception.Message);
                progress?.Report(new BackupProgress(BackupStage.Waiting, Reason: exception is MatBuException || job.IsLocal
                    ? exception.Message : T("Keine Verbindung zu MatBu. Es geht von selbst weiter.", "No connection to MatBu. It goes on by itself.")));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Run {Run} has failed", runId);
                await GiveUpAsync(runId, exception);
                throw;
            }
            await Task.Delay(pause, cancellationToken);
            pause = pause * 2 < LongestPause ? pause * 2 : LongestPause;
        }
    }

    /// <summary>The system lets go of it when the program ends, however it ends.</summary>
    private FileStream Lock()
    {
        Directory.CreateDirectory(Path.Combine(app.Paths.DataFolder, "jobs"));
        try { return new FileStream(Path.Combine(app.Paths.DataFolder, "jobs", job.Id + ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new AlreadyRunningException(); }
    }

    private async Task<BackupResult> TryAsync(string runId, IProgress<BackupProgress>? progress, Action moved, CancellationToken cancellationToken)
    {
        await using var start = await _place.StartAsync(runId, Patience, cancellationToken);
        if (start.Session is not { } session) return new BackupResult(start.State == "completed" ? BackupOutcome.Completed : BackupOutcome.Cancelled);

        ComputerSource Open() => new(MatBuApp.ComputerName, job.Folders, _excluded);
        ComputerSource? source = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var latest = new Latest(details => { moved(); progress?.Report(new BackupProgress(BackupStage.Running, details)); });
        var reports = ReportAsync(runId, latest, stop);
        SnapshotRunResult result;
        try
        {
            result = await _backup.RunAsync(() => { var opened = Open(); source ??= opened; return opened; }, start.Group, runId, new SnapshotTaskInfo { Name = job.IsLocal ? $"{MatBuApp.ComputerName} · {job.Name}" : MatBuApp.ComputerName }, session, latest, stop.Token, app.StateKeyFor(job));
        }
        catch (OperationCanceledException) when (latest.IsCancelled && !cancellationToken.IsCancellationRequested)
        {
            await _place.FinishAsync(start, runId, new RunEnd("cancelled"), null, cancellationToken);
            return new BackupResult(BackupOutcome.Cancelled);
        }
        finally
        {
            await stop.CancelAsync();
            await reports;
        }
        var inCloud = source?.InCloudCount ?? 0;
        // That a file lies in the cloud is no fault of the backup; the person sees how many there are.
        var warnings = result.Warnings.Where(text => !text.Contains(T("liegt nur in der Cloud", "only in the cloud"), StringComparison.OrdinalIgnoreCase)).ToList();
        await _place.FinishAsync(start, runId, new RunEnd("completed", Warnings: warnings, WarningCount: Math.Max(warnings.Count, result.WarningCount - inCloud), GoneFiles: result.GoneFiles), result, cancellationToken);
        return new BackupResult(BackupOutcome.Completed, result, inCloud);
    }

    /// <summary>Tells MatBu how far the run is and hears whether somebody has cancelled it there. That a report does not get through says nothing about the run.</summary>
    private async Task ReportAsync(string runId, Latest latest, CancellationTokenSource stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(ReportEvery, stop.Token);
                var now = latest.Value;
                try
                {
                    if (!await _place.ReportAsync(runId, new RunProgress(now is null ? "scanning" : "reading", now?.ReadBytes ?? 0, now?.Bytes ?? 0, now?.StoredBytes ?? 0, now?.TotalBytes ?? 0), stop.Token)) continue;
                    latest.IsCancelled = true;
                    await stop.CancelAsync();
                    return;
                }
                catch (Exception exception) when (exception is HttpRequestException or MatBuException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task GiveUpAsync(string runId, Exception exception)
    {
        _state.Update(state => state with { RunId = "", LastError = exception.Message });
        var reason = exception switch
        {
            RepositoryLimitException or MatBuException { Code: "limit" } => "limit",
            SnapshotSourceException => "source",
            UnauthorizedAccessException => "permission",
            _ => "other"
        };
        try { await _place.FinishAsync(null, runId, new RunEnd("failed", reason, exception.Message), null, new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token); }
        // After some days without a word MatBu ends the run itself.
        catch (Exception problem) when (problem is HttpRequestException or MatBuException or OperationCanceledException) { }
    }

    private bool IsTemporary(Exception exception) => exception switch
    {
        MatBuException answer => answer.IsTemporary,
        // The drive was pulled out in the middle; the next attempt finds out.
        RepositoryNotFoundException when job.IsLocal => true,
        SnapshotSourceException or RepositoryLimitException or RepositoryDamagedException or RepositoryOwnershipException or RepositoryNotFoundException or RepositoryKeyException => false,
        UnauthorizedAccessException or NotConnectedException or ArgumentException => false,
        // Everything else has to do with the way there: the session was lost, the line is down, the target is full or away.
        _ => exception is RepositoryException or HttpRequestException or IOException or TimeoutException or OperationCanceledException || exception.GetType().Name == "PrimaryUnavailableException"
    };

    private sealed class Latest(Action<SnapshotProgress> report) : IProgress<SnapshotProgress>
    {
        public SnapshotProgress? Value { get; private set; }
        public volatile bool IsCancelled;
        public void Report(SnapshotProgress value)
        {
            Value = value;
            report(value);
        }
    }
}

public sealed class AlreadyRunningException() : Exception(T("Diese Sicherung läuft gerade schon.", "This backup is running already."));
