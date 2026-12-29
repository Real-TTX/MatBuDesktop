using System.Security.Cryptography;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using Xunit;

namespace MatBuDesktop.Tests;

/// <summary>What tests of targets without a server need: files to back up, a folder that stands for a drive or a share, and a clock of their own.</summary>
public abstract class FolderTests : IDisposable
{
    private protected readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "matbu-client-" + Guid.NewGuid().ToString("N"))).FullName;
    private protected readonly string _data, _drive;
    private protected readonly Clock _time = new();

    protected FolderTests() => (_data, _drive) = (Directory.CreateDirectory(Path.Combine(_root, "daten")).FullName, Directory.CreateDirectory(Path.Combine(_root, "platte")).FullName);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        GC.SuppressFinalize(this);
    }

    private protected MatBuApp Start(string computer = "client") => new(new AppPaths(Path.Combine(_root, computer)) { IsSeparate = true }, "test", time: _time);
    private protected BackupJob Job => new() { Target = _drive, Folders = [_data] };
    private protected void Write(string path, int length) => Write(path, RandomNumberGenerator.GetBytes(length));
    private protected void Write(string path, byte[] content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_data, path))!);
        File.WriteAllBytes(Path.Combine(_data, path), content);
    }

    private protected static async Task<JobStatus> RunAsync(JobBackup job)
    {
        job.Start();
        try { await job.Ended.WaitAsync(TimeSpan.FromSeconds(60)); }
        catch (TimeoutException) { Assert.Fail($"Still {job.Status.State}: {job.Status.Reason}"); }
        return job.Status;
    }

    private protected async Task<Dictionary<string, string>> RestoreAsync(MatBuApp app, BackupJob job, string version)
    {
        var target = Path.Combine(_root, "zurück-" + Guid.NewGuid().ToString("N")[..6]);
        var report = await new RestoreService(app, job).RunAsync(version, [], target, null, default);
        Assert.Equal(0, report.ErrorCount);
        return Hashes(Path.Combine(target, ComputerPaths.ToBackup(_data)));
    }

    private protected static Dictionary<string, string> Hashes(string folder) =>
        Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToDictionary(file => Path.GetRelativePath(folder, file), file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))));

    private protected sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
