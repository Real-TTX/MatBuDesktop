using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;
using Microsoft.Extensions.Logging;

namespace MatBuDesktop.Core.Business;

public enum ComputerState { NotConnected, NoFolders, Ready, Running, Waiting, Paused, Failed, Disconnected, NoRoom, Overdue }

/// <summary>How things are with this computer, for the window and the icon next to the clock.</summary>
public sealed record ComputerStatus(ComputerState State, BackupProgress? Progress, string Reason, DateTimeOffset? LastBackup, DateTimeOffset? Next, ServerStatus? Server)
{
    public int? Percent => Progress?.Details is { TotalBytes: > 0 } details ? (int)Math.Clamp(details.Bytes * 100 / details.TotalBytes, 0, 99) : null;
}

/// <summary>
/// Backs up this computer while the program runs: by itself when it is time, at once when somebody asks for it. The person can pause it; that stays so after a restart.
/// </summary>
public sealed class ComputerBackup : IAsyncDisposable
{
    private static readonly TimeSpan AfterFailure = TimeSpan.FromMinutes(15), TooLong = TimeSpan.FromDays(7);
    private readonly MatBuApp _app;
    private readonly TimeProvider _time;
    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _end = new();
    private readonly Task _clock;
    private CancellationTokenSource? _stop;
    private Task _run = Task.CompletedTask;
    private BackupProgress? _progress;
    private ServerStatus? _server;
    private DateTimeOffset _notBefore;
    private bool _isDisconnected;

    public ComputerBackup(MatBuApp app, TimeProvider? time = null, bool isAutomatic = true)
    {
        (_app, _time) = (app, time ?? TimeProvider.System);
        _clock = isAutomatic ? RunClockAsync() : Task.CompletedTask;
    }

    /// <summary>Something is different; comes from any thread.</summary>
    public event Action? Changed;
    public event Action<BackupResult>? Completed;

    public ComputerStatus Status
    {
        get
        {
            var (settings, state) = (_app.Settings.Read(), _app.State.Read());
            lock (_gate)
            {
                var kind = !_app.IsConnected ? ComputerState.NotConnected
                    : _isDisconnected ? ComputerState.Disconnected
                    : _progress is { Stage: BackupStage.Waiting } ? ComputerState.Waiting
                    : _progress is not null ? ComputerState.Running
                    : settings.Folders.Count == 0 ? ComputerState.NoFolders
                    : state.IsPaused ? ComputerState.Paused
                    : _server is { LimitBytes: > 0 } server && server.UsedBytes >= server.LimitBytes ? ComputerState.NoRoom
                    : state.LastError.Length > 0 ? ComputerState.Failed
                    : state.LastBackup is { } last && _time.GetUtcNow() - last > TooLong ? ComputerState.Overdue
                    : ComputerState.Ready;
                return new ComputerStatus(kind, _progress, _progress?.Reason is { Length: > 0 } reason ? reason : _server?.Obstacle ?? state.LastError, state.LastBackup, Next(settings, state), _server);
            }
        }
    }

    /// <summary>Backs up now, or goes on where a paused or interrupted backup stopped.</summary>
    public void Start()
    {
        lock (_gate)
        {
            if (!_run.IsCompleted || _end.IsCancellationRequested) return;
            _app.State.Update(state => state with { IsPaused = false });
            _stop = CancellationTokenSource.CreateLinkedTokenSource(_end.Token);
            _progress = new BackupProgress(BackupStage.Connecting);
            var token = _stop.Token;
            _run = Task.Run(() => RunAsync(token));
        }
        Changed?.Invoke();
    }

    /// <summary>Stops, and nothing starts by itself until <see cref="Start"/>. What has arrived at MatBu does not have to be sent again.</summary>
    public async Task PauseAsync()
    {
        Task run;
        lock (_gate)
        {
            _app.State.Update(state => state with { IsPaused = true });
            _stop?.Cancel();
            run = _run;
        }
        await run;
        Changed?.Invoke();
    }

    public async Task ConnectAsync(string server, Func<PairingStart, Task> show, CancellationToken cancellationToken)
    {
        await _app.ConnectAsync(server, show, cancellationToken);
        lock (_gate) (_isDisconnected, _server, _notBefore) = (false, null, default);
        // A new connection may lead to another MatBu, which knows nothing of the backups so far.
        _app.State.Update(_ => new BackupState());
        await RefreshAsync(cancellationToken);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        await PauseAsync();
        await _app.DisconnectAsync(cancellationToken);
        lock (_gate) (_isDisconnected, _server) = (false, null);
        _app.State.Update(_ => new BackupState());
        Changed?.Invoke();
    }

    public void SetFolders(IReadOnlyList<string> folders)
    {
        foreach (var folder in folders) ComputerPaths.ToBackup(folder);
        _app.Settings.Update(settings => settings with { Folders = [.. folders.Select(Path.GetFullPath).Distinct(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)] });
        Changed?.Invoke();
    }

    /// <param name="hours">0 = only by hand.</param>
    public void SetEvery(int hours)
    {
        _app.Settings.Update(settings => settings with { EveryHours = Math.Clamp(hours, 0, 24 * 7) });
        Changed?.Invoke();
    }

    /// <summary>Asks MatBu for the room and whether this computer may still back up. Without a line the last answer stays.</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        if (!_app.IsConnected) return;
        try
        {
            var server = await _app.Client().HelloAsync(_app.Describe(), cancellationToken).WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);
            lock (_gate) (_server, _isDisconnected) = (server, false);
            if (server.LastBackup is { } last) _app.State.Update(state => state.LastBackup is null ? state with { LastBackup = last } : state);
        }
        catch (MatBuException exception) when (exception.IsDisconnected) { lock (_gate) _isDisconnected = true; }
        catch (Exception exception) when (exception is MatBuException or HttpRequestException or TimeoutException or IOException or NotConnectedException)
        {
            _app.LogFor<ComputerBackup>().LogInformation("MatBu did not say how things are: {Reason}", exception.Message);
        }
        Changed?.Invoke();
    }

    private DateTimeOffset? Next(AppSettings settings, BackupState state)
    {
        if (_progress is not null || state.IsPaused || _isDisconnected || settings.Folders.Count == 0) return null;
        // What was interrupted goes on, also when the person backs up only by hand.
        if (state.RunId.Length == 0 && settings.EveryHours == 0) return null;
        var due = state.RunId.Length > 0 || state.LastBackup is null ? DateTimeOffset.MinValue : state.LastBackup.Value.AddHours(settings.EveryHours);
        var (earliest, now) = (_notBefore > due ? _notBefore : due, _time.GetUtcNow());
        return earliest < now ? now : earliest;
    }

    private async Task RunClockAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20), _time);
        try
        {
            await RefreshAsync(_end.Token);
            for (var round = 1; await timer.WaitForNextTickAsync(_end.Token); round++)
            {
                if (round % 45 == 0) await RefreshAsync(_end.Token);
                if (IsDue()) Start();
            }
        }
        catch (OperationCanceledException) { }
    }

    internal bool IsDue() => Status is { State: not (ComputerState.NotConnected or ComputerState.NoRoom), Next: { } next } && next <= _time.GetUtcNow();

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        BackupResult? result = null;
        try
        {
            result = await new BackupService(_app).RunAsync(new Listener(this), cancellationToken);
            lock (_gate) _notBefore = default;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _app.LogFor<ComputerBackup>().LogWarning("The backup did not finish: {Reason}", exception.Message);
            lock (_gate)
            {
                _isDisconnected = exception is MatBuException { IsDisconnected: true };
                _notBefore = _time.GetUtcNow() + AfterFailure;
            }
            _app.State.Update(state => state with { LastError = exception.Message });
        }
        finally { lock (_gate) _progress = null; }
        if (result is { Outcome: BackupOutcome.Cancelled }) _app.State.Update(state => state with { IsPaused = true });
        if (!_end.IsCancellationRequested) await RefreshAsync(_end.Token).ContinueWith(_ => { }, TaskScheduler.Default);
        Changed?.Invoke();
        if (result is not null) Completed?.Invoke(result);
    }

    public async ValueTask DisposeAsync()
    {
        await _end.CancelAsync();
        try { await Task.WhenAll(_run, _clock).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (TimeoutException) { }
        _end.Dispose();
    }

    private sealed class Listener(ComputerBackup owner) : IProgress<BackupProgress>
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
            owner.Changed?.Invoke();
        }
    }
}
