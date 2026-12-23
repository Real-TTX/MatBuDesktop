using MatBu.Services.Repository;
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
public sealed class BackupService(MatBuApp app)
{
    private static readonly TimeSpan ReportEvery = TimeSpan.FromSeconds(5);
    private readonly ILogger _logger = app.LogFor<BackupService>();
    private readonly SourceBackup _backup = new(new SnapshotBuilder(app.LogFor<SnapshotBuilder>()), app.Paths.DataFolder, Environment.MachineName, app.Version);

    /// <summary>How long a request is repeated before the run starts a new session, and the longest pause between two attempts.</summary>
    public TimeSpan Patience { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan LongestPause { get; init; } = TimeSpan.FromMinutes(1);

    public async Task<BackupResult> RunAsync(IProgress<BackupProgress>? progress, CancellationToken cancellationToken)
    {
        var client = app.Client();
        // Two at once would take the connection away from each other, again and again.
        using var only = Lock();
        // Written down before the first word to the server: after a power cut it is the same run.
        var runId = app.State.Update(state => state.RunId.Length > 0 ? state : state with { RunId = Guid.NewGuid().ToString("N") }).RunId;
        var pause = TimeSpan.FromSeconds(2);
        while (true)
        {
            progress?.Report(new BackupProgress(BackupStage.Connecting));
            try
            {
                var result = await TryAsync(client, runId, progress, () => pause = TimeSpan.FromSeconds(2), cancellationToken);
                app.State.Update(state => state with { RunId = "", LastError = "", LastBackup = result.Outcome == BackupOutcome.Completed ? DateTimeOffset.UtcNow : state.LastBackup });
                return result;
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && IsTemporary(exception))
            {
                _logger.LogWarning("Run {Run} waits: {Reason}", runId, exception.Message);
                progress?.Report(new BackupProgress(BackupStage.Waiting, Reason: exception is MatBuException
                    ? exception.Message : T("Keine Verbindung zu MatBu. Es geht von selbst weiter.", "No connection to MatBu. It goes on by itself.")));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Run {Run} has failed", runId);
                await GiveUpAsync(client, runId, exception);
                throw;
            }
            await Task.Delay(pause, cancellationToken);
            pause = pause * 2 < LongestPause ? pause * 2 : LongestPause;
        }
    }

    /// <summary>The system lets go of it when the program ends, however it ends.</summary>
    private FileStream Lock()
    {
        Directory.CreateDirectory(app.Paths.DataFolder);
        try { return new FileStream(Path.Combine(app.Paths.DataFolder, "backup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new AlreadyRunningException(); }
    }

    private async Task<BackupResult> TryAsync(MatBuClient client, string runId, IProgress<BackupProgress>? progress, Action moved, CancellationToken cancellationToken)
    {
        var start = await client.StartRunAsync(runId, cancellationToken);
        if (start.State != "running") return new BackupResult(start.State == "completed" ? BackupOutcome.Completed : BackupOutcome.Cancelled);

        var settings = app.Settings.Read();
        ComputerSource Open() => new(Environment.MachineName, settings.Folders, settings.Excluded);
        ComputerSource? source = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var latest = new Latest(details => { moved(); progress?.Report(new BackupProgress(BackupStage.Running, details)); });
        var reports = ReportAsync(client, runId, latest, stop);
        SnapshotRunResult result;
        try
        {
            await using var session = await client.OpenSessionAsync(start.SessionId, Patience, stop.Token);
            result = await _backup.RunAsync(() => { var opened = Open(); source ??= opened; return opened; }, start.Group, runId, new SnapshotTaskInfo { Name = Environment.MachineName }, session, latest, stop.Token);
        }
        catch (OperationCanceledException) when (latest.IsCancelled && !cancellationToken.IsCancellationRequested)
        {
            await client.FinishAsync(runId, new RunEnd("cancelled"), cancellationToken);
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
        await client.FinishAsync(runId, new RunEnd("completed", Warnings: warnings, WarningCount: Math.Max(warnings.Count, result.WarningCount - inCloud), GoneFiles: result.GoneFiles), cancellationToken);
        return new BackupResult(BackupOutcome.Completed, result, inCloud);
    }

    /// <summary>Tells MatBu how far the run is and hears whether somebody has cancelled it there. That a report does not get through says nothing about the run.</summary>
    private async Task ReportAsync(MatBuClient client, string runId, Latest latest, CancellationTokenSource stop)
    {
        try
        {
            while (true)
            {
                await Task.Delay(ReportEvery, stop.Token);
                var now = latest.Value;
                try
                {
                    if (!await client.ReportAsync(runId, new RunProgress(now is null ? "scanning" : "reading", now?.ReadBytes ?? 0, now?.Bytes ?? 0, now?.StoredBytes ?? 0, now?.TotalBytes ?? 0), stop.Token)) continue;
                    latest.IsCancelled = true;
                    await stop.CancelAsync();
                    return;
                }
                catch (Exception exception) when (exception is HttpRequestException or MatBuException) { }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task GiveUpAsync(MatBuClient client, string runId, Exception exception)
    {
        app.State.Update(state => state with { RunId = "", LastError = exception.Message });
        var reason = exception switch
        {
            RepositoryLimitException or MatBuException { Code: "limit" } => "limit",
            SnapshotSourceException => "source",
            UnauthorizedAccessException => "permission",
            _ => "other"
        };
        try { await client.FinishAsync(runId, new RunEnd("failed", reason, exception.Message), new CancellationTokenSource(TimeSpan.FromSeconds(30)).Token); }
        // After some days without a word MatBu ends the run itself.
        catch (Exception problem) when (problem is HttpRequestException or MatBuException or OperationCanceledException) { }
    }

    private static bool IsTemporary(Exception exception) => exception switch
    {
        MatBuException answer => answer.IsTemporary,
        SnapshotSourceException or RepositoryLimitException or RepositoryDamagedException or RepositoryOwnershipException or RepositoryNotFoundException => false,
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

public sealed class AlreadyRunningException() : Exception(T("Dieser Computer wird gerade schon gesichert.", "This computer is being backed up already."));
