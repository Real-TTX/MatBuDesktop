using System.Reflection;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;

const string Usage = """
    matbu connect <address>              connect this computer in the browser
    matbu disconnect                     the backups stay at the server
    matbu add [--encrypt] <target> <folder> [...]
                                         a new backup; the target is a folder, a drive, a share or "matbu" for the connected one.
                                         --encrypt shows the recovery key and asks whether you have kept it
    matbu key <n> [<file>]               the recovery key of backup n, or a file with it
    matbu unlock <n> [<file>]            takes the recovery key of encrypted backups at the target of backup n, typed or from a file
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
        case ["add", "--encrypt", var target, .. var folders]:
            return await AddAsync(target, folders, isEncrypted: true);
        case ["add", var target, .. var folders]:
            return await AddAsync(target, folders, isEncrypted: false);
        case ["key", var number, .. var file]:
            var asked = Job(number);
            if (!asked.IsEncrypted) throw new ArgumentException("The backups at this target are not encrypted.");
            var kept = app.Keys.Find(asked.KeyId) ?? throw new KeyMissingException(asked.Target, app.Keys.IsLocked(asked.KeyId));
            if (file is [var to, ..]) KeyStore.WriteFile(kept, asked.Name, asked.Target, to, mayReplace: false);
            else Console.WriteLine(kept.ToRecoveryText());
            return 0;
        case ["unlock", var number, .. var file]:
            await new FolderPlace(app, Local(number)).UnlockAsync(file is [var from, ..] ? File.ReadAllText(from) : Ask("Recovery key: "), isOnlyThis: true, stop.Token);
            Console.WriteLine("The key fits.");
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
                Console.WriteLine($"{index + 1}  {job.Name}: {string.Join(", ", job.Folders)} -> {(job.IsLocal ? job.Target : app.Settings.Read().Server)}{(job.IsEncrypted ? " (encrypted)" : "")}");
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
                Console.WriteLine($"{computer.Name}{(computer.IsThis ? " (this one)" : "")}{(computer.IsLocked ? " (encrypted, \"matbu unlock\" takes the key)" : "")}");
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

BackupJob Local(string number) => Job(number) is { IsLocal: true } job ? job : throw new ArgumentException("The server encrypts there.");

string Ask(string question)
{
    Console.Write(question);
    return Console.ReadLine() ?? "";
}

// A key is never an argument: every program can see the arguments of the others.
async Task<int> AddAsync(string target, string[] folders, bool isEncrypted)
{
    // "--encrypt" in the wrong place would become a folder, and the backup a readable one.
    if (folders.Append(target).Any(word => word.StartsWith("--", StringComparison.Ordinal)))
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }
    var job = new BackupJob { Target = target == "matbu" ? "" : FolderPlace.TargetOf(target), Folders = folders };
    await using var backups = new Backups(app, isAutomatic: false);
    if (job.IsLocal)
    {
        var place = new FolderPlace(app, job);
        var look = await place.LookAsync(stop.Token);
        if (look.IsLocked && Ask("Here are encrypted backups of a computer with this name. Their recovery key, or nothing to go on without it: ") is { Length: > 0 } text)
            look = await place.UnlockOwnAsync(text, stop.Token);
        if (isEncrypted && look is { IsUsed: true, KeyId: "" }) throw new ArgumentException("Here are readable backups of this computer already. Encrypted ones need another target.");
        if (look.KeyId.Length > 0) Console.WriteLine("The target is encrypted, and its key is known.");
        job = job with { KeyId = look.KeyId };
    }
    else if (isEncrypted) throw new ArgumentException("The server encrypts there.");
    if (isEncrypted && !job.IsEncrypted)
    {
        var key = RepositoryKey.Create();
        Console.Write(KeyStore.ToFile(key, Backups.NameOf(job.Target)));
        if (Ask("Type \"yes\" when you have kept the key: ").Trim() is not ("yes" or "ja"))
        {
            Console.Error.WriteLine("Nothing was added.");
            return 1;
        }
        app.Keys.Save(key);
        job = job with { KeyId = key.Id };
    }
    Console.WriteLine($"{backups.Save(job).Job.Name} is backup {app.Settings.Read().Jobs.Count}.");
    return 0;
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
