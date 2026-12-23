using System.Reflection;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Server;

const string Usage = """
    matbu connect <address>              connect this computer in the browser
    matbu disconnect                     the backups stay at the server
    matbu folders <folder> [...]         what is backed up
    matbu exclude [<folder> ...]         what is left out of it
    matbu status
    matbu backup                         goes on with an interrupted backup
    matbu versions
    matbu restore <version> <folder> [<path in the version> ...]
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
        case ["folders", .. var folders]:
            foreach (var folder in folders) ComputerPaths.ToBackup(folder);
            app.Settings.Update(settings => settings with { Folders = [.. folders.Select(Path.GetFullPath)] });
            return 0;
        case ["exclude", .. var folders]:
            app.Settings.Update(settings => settings with { Excluded = [.. folders.Select(Path.GetFullPath)] });
            return 0;
        case ["status"]:
            Console.WriteLine(await app.Client().HelloAsync(app.Describe(), stop.Token));
            Console.WriteLine($"Folders: {string.Join(", ", app.Settings.Read().Folders)}\nOpen run: {app.State.Read().RunId}");
            return 0;
        case ["backup"]:
            var result = await new BackupService(app).RunAsync(new Printer<BackupProgress>(item => item.Stage switch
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
        case ["versions"]:
            foreach (var computer in await app.Client().ComputersAsync(stop.Token))
            {
                Console.WriteLine($"{computer.Name}{(computer.IsThis ? " (this one)" : "")}");
                foreach (var item in computer.Versions) Console.WriteLine($"  {item.Id}  {item.Date.ToLocalTime():yyyy-MM-dd HH:mm}  {item.Bytes} bytes");
            }
            return 0;
        case ["restore", var number, var folder, .. var paths] when long.TryParse(number, out var id):
            Console.WriteLine(await new RestoreService(app).RunAsync(id, paths, folder, new Printer<RestoreProgress>(item => $"{item.Files} files, {item.Bytes >> 20} of {item.TotalBytes >> 20} MiB"), stop.Token));
            return 0;
        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (OperationCanceledException) when (stop.IsCancellationRequested) { return 130; }
catch (Exception exception) when (exception is MatBuException or HttpRequestException or IOException or ArgumentException or NotConnectedException or AlreadyRunningException or UnauthorizedAccessException)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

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
