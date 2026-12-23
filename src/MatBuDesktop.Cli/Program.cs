using System.Reflection;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;

const string Usage = """
    matbu connect <address>              connect this computer in the browser
    matbu disconnect                     the backups stay at the server
    matbu add <target> <folder> [...]    a new backup; the target is a folder, a drive, a share or "matbu" for the connected one
    matbu exclude <n> [<folder> ...]     what backup n leaves out
    matbu remove <n>                     what has been backed up stays
    matbu status
    matbu backup [<n>]                   goes on with an interrupted backup
    matbu versions [<n>]
    matbu restore <n> <version> <folder> [<path in the version> ...]
    """;

var version = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
using var app = new MatBuApp(AppPaths.Find(), version);
using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) => { pressed.Cancel = true; stop.Cancel(); };
try
{
    switch (args)
    {
        case ["connect", var address]:
            await app.ConnectAsync(address, start =>
            {
                Console.WriteLine($"{start.VerificationUrl}\n{start.UserCode}");
                return Task.CompletedTask;
            }, stop.Token);
            Console.WriteLine($"Connected as {app.Settings.Read().AccountName}.");
            return 0;
        case ["disconnect"]:
            await app.DisconnectAsync(stop.Token);
            return 0;
        case ["add", var target, .. var folders]:
            await using (var backups = new Backups(app, isAutomatic: false))
                Console.WriteLine($"{backups.Save(new BackupJob { Target = target == "matbu" ? "" : FolderPlace.TargetOf(target), Folders = folders }).Job.Name} is backup {app.Settings.Read().Jobs.Count}.");
            return 0;
        case ["exclude", var number, .. var folders]:
            await using (var backups = new Backups(app, isAutomatic: false)) backups.Save(Job(number) with { Excluded = [.. folders.Select(Path.GetFullPath)] });
            return 0;
        case ["remove", var number]:
            await using (var backups = new Backups(app, isAutomatic: false)) await backups.RemoveAsync(Job(number).Id);
            return 0;
        case ["status"]:
            foreach (var (job, index) in app.Settings.Read().Jobs.Select((job, index) => (job, index)))
            {
                Console.WriteLine($"{index + 1}  {job.Name}: {string.Join(", ", job.Folders)} -> {(job.IsLocal ? job.Target : app.Settings.Read().Server)}");
                try { Console.WriteLine($"   {await app.PlaceOf(job).StatusAsync(stop.Token)}"); }
                catch (Exception exception) when (exception is MatBuException or HttpRequestException or IOException or NotConnectedException or RepositoryException) { Console.WriteLine("   " + exception.Message); }
                Console.WriteLine($"   {app.StateOf(job.Id).Read()}");
            }
            return 0;
        case ["backup", .. var which]:
            var result = await new BackupService(app, Job(which.FirstOrDefault())).RunAsync(new Printer<BackupProgress>(item => item.Stage switch
            {
                BackupStage.Running => $"{item.Details!.Files} files, {item.Details.Bytes >> 20} of {item.Details.TotalBytes >> 20} MiB, read {item.Details.ReadBytes >> 20}, sent {item.Details.SentBytes >> 20}",
                BackupStage.Waiting => "Waiting: " + item.Reason,
                _ => "Connecting"
            }), stop.Token);
            if (result.Details is { } details)
                Console.WriteLine($"{result.Outcome}: {details.Snapshot.Stats.Files} files, {details.Snapshot.Stats.Bytes} bytes, new {details.Snapshot.Stats.StoredBytes}, warnings {details.WarningCount}, in the cloud {result.InCloud}");
            else Console.WriteLine(result.Outcome);
            foreach (var warning in result.Details?.Warnings ?? []) Console.WriteLine("  " + warning);
            return result.Outcome == BackupOutcome.Completed ? 0 : 3;
        case ["versions", .. var which]:
            foreach (var computer in await app.PlaceOf(Job(which.FirstOrDefault())).ComputersAsync(isOnlyThis: false, stop.Token))
            {
                Console.WriteLine($"{computer.Name}{(computer.IsThis ? " (this one)" : "")}");
                foreach (var item in computer.Versions) Console.WriteLine($"  {item.Id}  {item.Date.ToLocalTime():yyyy-MM-dd HH:mm}  {item.Bytes} bytes");
            }
            return 0;
        case ["restore", var number, var id, var folder, .. var paths]:
            Console.WriteLine(await new RestoreService(app, Job(number)).RunAsync(id, paths, folder, new Printer<RestoreProgress>(item => $"{item.Files} files, {item.Bytes >> 20} of {item.TotalBytes >> 20} MiB"), stop.Token));
            return 0;
        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
catch (Exception exception) when (exception is MatBuException or HttpRequestException or IOException or ArgumentException or NotConnectedException or AlreadyRunningException or UnauthorizedAccessException or RepositoryException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

BackupJob Job(string? number) => app.Settings.Read().Jobs.ElementAtOrDefault(int.TryParse(number ?? "1", out var index) ? index - 1 : -1) ?? throw new ArgumentException("There is no such backup. \"matbu status\" lists them.");

/// <summary>One line per second at most.</summary>
internal sealed class Printer<T>(Func<T, string> describe) : IProgress<T>
{
    private readonly Lock _gate = new();
    private long _next;
    private string _last = "";

    public void Report(T value)
    {
        lock (_gate)
        {
            var text = describe(value);
            if (Environment.TickCount64 < _next && text.Split(' ')[0] == _last || text.Length == 0) return;
            (_next, _last) = (Environment.TickCount64 + 1000, text.Split(' ')[0]);
            Console.WriteLine(text);
        }
    }
}
