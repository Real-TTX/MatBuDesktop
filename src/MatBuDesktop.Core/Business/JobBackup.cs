using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using Microsoft.Extensions.Logging;

namespace MatBuDesktop.Core.Business;

/// <summary>The order says what the icon next to the clock shows when there are several jobs: the first one wins.</summary>
public enum JobState { Running, Disconnected, Locked, Failed, Damaged, NoRoom, Held, Overdue, Waiting, Missing, Paused, Ready }

/// <summary>How things are with one job, for the window and the icon next to the clock.</summary>
public sealed record JobStatus(BackupJob Job, JobState State, BackupProgress? Progress, string Reason, DateTimeOffset? LastBackup, DateTimeOffset? Next, PlaceStatus? Place)
{
    public int? Percent => Progress?.Details is { TotalBytes: > 0 } details ? (int)Math.Clamp(details.Bytes * 100 / details.TotalBytes, 0, 99) : null;
    public bool IsBusy => Progress is not null;
    /// <summary><see cref="JobState.Locked"/> on Linux: what is missing lies in a closed keyring.</summary>
    public bool IsKeyringLocked { get; init; }
}

/// <summary>One job while the program runs: backs up by itself when it is time, at once when somebody asks for it. The person can pause it; that stays so after a restart.</summary>
public sealed class JobBackup
{
    private static readonly TimeSpan AfterFailure = TimeSpan.FromMinutes(15), AfterMissing = TimeSpan.FromMinutes(1), TooLong = TimeSpan.FromDays(7);
    private readonly MatBuApp _app;
    private readonly TimeProvider _time;
    private readonly CancellationToken _end;
    private readonly Action _changed;
    private readonly Lock _gate = new();
    private readonly JsonFile<BackupState> _state;
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;
    private BackupProgress? _progress;
    private PlaceStatus? _place;
    private DateTimeOffset _notBefore;
    private bool _isDisconnected, _isMissing, _isLocked, _isKeyringLocked;

    internal JobBackup(MatBuApp app, string id, TimeProvider time, Action changed, CancellationToken end)
    {
        (_app, Id, _time, _changed, _end, _state) = (app, id, time, changed, end, app.StateOf(id));
    }

    public string Id { get; }
    /// <summary>Always as it is saved now.</summary>
    public BackupJob Job => _app.FindJob(Id) ?? new BackupJob { Id = Id };

    public JobStatus Status
    {
        get
        {
            var (job, state) = (Job, _state.Read());
            lock (_gate)
            {
                var kind = _progress is { Stage: BackupStage.Waiting } ? JobState.Waiting
                    : _progress is not null ? JobState.Running
                    : _isDisconnected || !job.IsLocal && !_app.IsConnected ? JobState.Disconnected
                    : _isLocked ? JobState.Locked
                    : state.IsPaused ? JobState.Paused
                    : _place is { LimitBytes: > 0 } place && place.UsedBytes >= place.LimitBytes ? JobState.NoRoom
                    : state.LastError.Length > 0 ? JobState.Failed
                    : state.IsDamaged ? JobState.Damaged
                    : state.IsHeld ? JobState.Held
                    : state.LastBackup is { } last && _time.GetUtcNow() - last > TooLong ? JobState.Overdue
                    : _isMissing ? JobState.Missing
                    : JobState.Ready;
                var reason = _progress?.Reason is { Length: > 0 } waits ? waits : _place?.Obstacle is { Length: > 0 } obstacle ? obstacle : state.LastError;
                return new JobStatus(job, kind, _progress, reason, state.LastBackup, Next(job, state), _place) { IsKeyringLocked = kind == JobState.Locked && _isKeyringLocked };
            }
        }
    }

    /// <summary>Backs up now, or goes on where a paused or interrupted backup stopped.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (_progress is not null || _end.IsCancellationRequested || _app.FindJob(Id) is null) return;
            _state.Update(state => state with { IsPaused = false });
            _stop = CancellationTokenSource.CreateLinkedTokenSource(_end);
            _progress = new BackupProgress(BackupStage.Connecting);
            // The run before may still ask its target for the room.
            var (token, before) = (_stop.Token, _run);
            _run = before.ContinueWith(_ => RunAsync(token), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
        }
        _changed();
    }

    /// <summary>Stops, and nothing starts by itself until <see cref="Start"/>. What has arrived at the target does not have to be sent again.</summary>
    public async Task PauseAsync()
    {
        lock (_gate) _state.Update(state => state with { IsPaused = true });
        await StopAsync();
        _changed();
    }

    /// <summary>Ends when the last backup has, and the room at its target is known.</summary>
    internal Task Ended
    {
        get { lock (_gate) return _run; }
    }

    /// <summary>Ends what runs, without a word about later.</summary>
    internal async Task StopAsync()
    {
        Task run;
        lock (_gate)
        {
            _stop?.Cancel();
            run = _run;
        }
        await run;
    }

    /// <summary>That so many files are gone is as it should be: old versions may go again.</summary>
    public void Release()
    {
        _state.Update(state => state with { IsHeld = false });
        _changed();
    }

    /// <summary>A new connection may lead to another MatBu, which knows nothing of the backups so far.</summary>
    internal void Forget()
    {
        lock (_gate) (_isDisconnected, _isMissing, _isLocked, _place, _notBefore) = (false, false, false, null, default);
        _state.Update(_ => new BackupState());
    }

    /// <summary>Asks the target for the room and whether this computer may still back up. Without an answer the last one stays.</summary>
    internal async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var job = Job;
        if (!job.IsLocal && !_app.IsConnected) return;
        try
        {
            var place = await Task.Run(() => _app.PlaceOf(job).StatusAsync(cancellationToken), cancellationToken).WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            lock (_gate) (_place, _isDisconnected, _isMissing, _isLocked) = (place, false, false, false);
            if (place.LastBackup is { } last) _state.Update(state => state.LastBackup is null ? state with { LastBackup = last } : state);
        }
        catch (MatBuException exception) when (exception.IsDisconnected) { lock (_gate) _isDisconnected = true; }
        catch (PlaceMissingException) { lock (_gate) _isMissing = true; }
        catch (KeyMissingException exception) { lock (_gate) (_isLocked, _isKeyringLocked, _isMissing) = (true, exception.IsKeyringLocked, false); }
        catch (Exception exception) when (exception is MatBuException or HttpRequestException or TimeoutException or IOException or NotConnectedException or UnauthorizedAccessException)
        {
            _app.LogFor<JobBackup>().LogInformation("The target did not say how things are: {Reason}", exception.Message);
        }
        _changed();
    }

    private DateTimeOffset? Next(BackupJob job, BackupState state)
    {
        if (_progress is not null || state.IsPaused || _isDisconnected || _isLocked || job.Folders.Count == 0) return null;
        // What was interrupted goes on, also when the person backs up only by hand.
        if (state.RunId.Length == 0 && job.EveryHours == 0) return null;
        var due = state.RunId.Length > 0 || state.LastBackup is null ? DateTimeOffset.MinValue : state.LastBackup.Value.AddHours(job.EveryHours);
        var (earliest, now) = (_notBefore > due ? _notBefore : due, _time.GetUtcNow());
        return earliest < now ? now : earliest;
    }

    internal bool IsDue() => Status is { State: not (JobState.Disconnected or JobState.NoRoom), Next: { } next } && next <= _time.GetUtcNow();

    /// <summary>A drive that is not plugged in is no failure: the job waits for it without a run.</summary>
    internal async Task<bool> IsThereAsync()
    {
        var job = Job;
        if (!job.IsLocal) return true;
        // A share that is away lets the system wait for a while.
        var isThere = await Task.Run(() => Directory.Exists(job.Target));
        bool isOther;
        lock (_gate) (isOther, _isMissing) = (_isMissing == isThere, !isThere);
        if (isOther) _changed();
        return isThere;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        BackupResult? result = null;
        try
        {
            result = await new BackupService(_app, Job).RunAsync(new Listener(this), cancellationToken);
            lock (_gate) (_notBefore, _isMissing, _isLocked) = (default, false, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (PlaceMissingException exception)
        {
            _app.LogFor<JobBackup>().LogInformation("The backup waits: {Reason}", exception.Message);
            lock (_gate) (_isMissing, _notBefore) = (true, _time.GetUtcNow() + AfterMissing);
            // Not the drive of the backups so far: only the person can say what is right.
            if (exception.IsOther) _state.Update(state => state with { LastError = exception.Message });
        }
        catch (KeyMissingException exception)
        {
            _app.LogFor<JobBackup>().LogInformation("The backup waits: {Reason}", exception.Message);
            lock (_gate) (_isLocked, _isKeyringLocked, _isMissing) = (true, exception.IsKeyringLocked, false);
        }
        catch (Exception exception)
        {
            _app.LogFor<JobBackup>().LogWarning("The backup did not finish: {Reason}", exception.Message);
            lock (_gate)
            {
                _isDisconnected = exception is MatBuException { IsDisconnected: true };
                _notBefore = _time.GetUtcNow() + AfterFailure;
            }
            _state.Update(state => state with { LastError = exception.Message });
        }
        finally { lock (_gate) _progress = null; }
        if (result is { Outcome: BackupOutcome.Cancelled }) _state.Update(state => state with { IsPaused = true });
        if (!_end.IsCancellationRequested && !cancellationToken.IsCancellationRequested) await RefreshAsync(_end).ContinueWith(_ => { }, TaskScheduler.Default);
        _changed();
    }

    private sealed class Listener(JobBackup owner) : IProgress<BackupProgress>
    {
        private long _next;

        public void Report(BackupProgress value)
        {
            bool isOther;
            lock (owner._gate)
            {
                if (owner._progress is null) return;
                isOther = owner._progress.Stage != value.Stage;
                owner._progress = value;
            }
            // Twice a second is enough for a window.
            if (!isOther && Environment.TickCount64 < Interlocked.Read(ref _next)) return;
            Interlocked.Exchange(ref _next, Environment.TickCount64 + 500);
            owner._changed();
        }
    }
}
