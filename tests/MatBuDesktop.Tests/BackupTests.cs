using System.Security.Cryptography;
using MatBu.Data;
using MatBu.Logic;
using MatBu.Models;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Server;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace MatBuDesktop.Tests;

public sealed class BackupTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "matbu-client-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly WebApplicationFactory<PersistentStore> _site;
    private readonly Line _line;

    public BackupTests()
    {
        Environment.SetEnvironmentVariable("MATBU_DATA_PATH", Path.Combine(_root, "server"));
        Environment.SetEnvironmentVariable("MATBU_PROXMOX_PORT", "0");
        _site = new WebApplicationFactory<PersistentStore>().WithWebHostBuilder(host => host.UseContentRoot(Directory.CreateDirectory(Path.Combine(_root, "site")).FullName));
        _line = new Line(_site.Server.CreateHandler());
        Store.Update(data => data.Objects.Add(new BackupObject { Id = 91, Name = "Archiv", Kind = ObjectKind.LocalFolder, Direction = ObjectDirection.Both, Location = Directory.CreateDirectory(Path.Combine(_root, "archiv")).FullName, InstanceId = 1 }));
        DesktopLogic.SaveProfile(Admin, 0, new DesktopProfileInput(true, 91, 0, "30 Tage", 3, 0, ""));
    }

    private PersistentStore Store => _site.Services.GetRequiredService<PersistentStore>();
    private Biz Admin => new(Store, Store.Query(data => data.Users.First(user => user.Role == UserRole.Admin)), _site.Services);

    public void Dispose()
    {
        _site.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private string Write(string path, int length)
    {
        var file = Path.Combine(_root, "daten", path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(length));
        return file;
    }

    private MatBuApp Start() => new(new AppPaths(Path.Combine(_root, "client")) { IsSeparate = true }, "test", _line);

    private async Task<MatBuApp> ConnectAsync()
    {
        var app = Start();
        await app.ConnectAsync("http://localhost", start => { DesktopLogic.Connect(Admin, start.UserCode); return Task.CompletedTask; }, default);
        app.Settings.Update(settings => settings with { Folders = [Path.Combine(_root, "daten")] });
        return app;
    }

    [Fact]
    public async Task A_run_goes_on_after_the_line_broke_and_the_program_ended_and_everything_comes_back()
    {
        for (var number = 0; number < 12; number++) Write($"ordner {number}/bild.bin", 3 << 20);
        Write("brief ä.txt", 12);
        Write("leer.txt", 0);
        string runId;
        using (var app = await ConnectAsync())
        {
            // The line dies in the middle, and before it comes back somebody switches the computer off.
            using var off = new CancellationTokenSource();
            _line.BreakAfter("put", 2);
            var waits = new Progress(item => { if (item.Stage == BackupStage.Waiting) off.Cancel(); });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new BackupService(app) { Patience = TimeSpan.FromSeconds(1) }.RunAsync(waits, off.Token));
            runId = app.State.Read().RunId;
            Assert.NotEmpty(runId);
        }

        _line.Repair();
        using var again = Start();
        var result = await new BackupService(again).RunAsync(null, default);
        Assert.Equal((BackupOutcome.Completed, 14L, 0L), (result.Outcome, result.Details!.Snapshot.Stats.Files, result.Details.WarningCount));
        Assert.Equal(runId, result.Details.Snapshot.RunId);
        Assert.Empty(again.State.Read().RunId);

        var computer = Assert.Single(await again.Client().ComputersAsync(default));
        await new RestoreService(again).RunAsync(Assert.Single(computer.Versions).Id, [], Path.Combine(_root, "zurück"), null, default);
        Assert.Equal(Hashes(Path.Combine(_root, "daten")), Hashes(Path.Combine(_root, "zurück", ComputerPaths.ToBackup(Path.Combine(_root, "daten")))));
    }

    [Fact]
    public async Task A_second_backup_at_the_same_time_and_a_disconnected_computer_are_refused()
    {
        Write("a.txt", 5);
        using var app = await ConnectAsync();
        using (new FileStream(Path.Combine(app.Paths.DataFolder, "backup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            await Assert.ThrowsAsync<AlreadyRunningException>(() => new BackupService(app).RunAsync(null, default));
        await DesktopLogic.DisconnectAsync(Admin, Store.Query(data => data.DesktopDevices.Single().Id));
        Assert.True((await Assert.ThrowsAsync<MatBuException>(() => new BackupService(app).RunAsync(null, default))).IsDisconnected);
    }

    [Fact]
    public async Task What_is_left_out_and_what_the_system_puts_down_for_itself_does_not_come_along()
    {
        Write("behalten/a.txt", 5);
        Write("behalten/Thumbs.db", 5);
        Write("cache/b.txt", 5);
        var folder = Path.Combine(_root, "daten");
        await using var source = new ComputerSource("PC", [folder, Path.Combine(folder, "behalten"), Path.Combine(_root, "gibt es nicht")], [Path.Combine(folder, "cache")]);
        var found = new List<SourceEntry>();
        await foreach (var item in source.ScanAsync(default)) found.Add(item);
        Assert.Equal(["a.txt"], found.Where(item => item.Entry.Type == EntryType.File && item.Error is null).Select(item => item.Entry.Name));
        // A chosen folder that is missing is told, so its last version stays.
        Assert.Equal("gibt es nicht", Assert.Single(found, item => item.Error is not null).Entry.Name);
        Assert.Equal(found.Select(item => item.Entry.Path).Distinct().Count(), found.Count);
    }

    [Theory]
    [InlineData(@"C:\Users\Anna\", "C/Users/Anna"), InlineData(@"d:\", "D")]
    public void A_drive_is_the_first_folder_of_a_version(string local, string backup)
    {
        if (!OperatingSystem.IsWindows()) return;
        Assert.Equal(backup, ComputerPaths.ToBackup(local));
        Assert.Equal(local.TrimEnd('\\'), ComputerPaths.ToLocal(backup)!.TrimEnd('\\'), ignoreCase: true);
        Assert.Throws<ArgumentException>(() => ComputerPaths.ToBackup(@"\\nas\daten"));
    }

    private static List<string> Hashes(string folder) =>
        [.. Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file) + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)))).Order(StringComparer.Ordinal)];

    private sealed class Progress(Action<BackupProgress> report) : IProgress<BackupProgress>
    {
        public void Report(BackupProgress value) => report(value);
    }

    /// <summary>The way to MatBu, which can break.</summary>
    private sealed class Line(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        private string _operation = "";
        private int _left = int.MaxValue;
        private volatile bool _isDown;

        public void BreakAfter(string operation, int count) => (_operation, _left) = (operation, count);
        public void Repair() => (_operation, _left, _isDown) = ("", int.MaxValue, false);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (_operation.Length > 0 && request.RequestUri!.AbsolutePath.EndsWith("/" + _operation, StringComparison.Ordinal) && Interlocked.Decrement(ref _left) < 0) _isDown = true;
            return _isDown ? throw new HttpRequestException("down") : await base.SendAsync(request, cancellationToken);
        }

        // The programs come and go, the line stays.
        protected override void Dispose(bool disposing) { }
    }
}
