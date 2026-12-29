using System.Security.Cryptography;
using MatBu.Data;
using MatBu.Logic;
using MatBu.Models;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]

namespace MatBuDesktop.Tests;

/// <summary>A real MatBu in memory with a target, a folder with files of a person, and the way between them.</summary>
public sealed class TestServer : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "matbu-client-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly WebApplicationFactory<PersistentStore> _site;

    public TestServer()
    {
        Environment.SetEnvironmentVariable("MATBU_DATA_PATH", Path.Combine(_root, "server"));
        Environment.SetEnvironmentVariable("MATBU_PROXMOX_PORT", "0");
        _site = new WebApplicationFactory<PersistentStore>().WithWebHostBuilder(host => host.UseContentRoot(Directory.CreateDirectory(Path.Combine(_root, "site")).FullName));
        Way = new Line(_site.Server.CreateHandler());
        Store.Update(data => data.Objects.Add(new BackupObject { Id = 91, Name = "Archiv", Kind = ObjectKind.LocalFolder, Direction = ObjectDirection.Both, Location = Directory.CreateDirectory(Path.Combine(_root, "archiv")).FullName, InstanceId = 1 }));
        DesktopLogic.SaveProfile(Admin, 0, new DesktopProfileInput(true, 91, 0, "30 Tage", 3, 0, ""));
    }

    public Line Way { get; }
    private PersistentStore Store => _site.Services.GetRequiredService<PersistentStore>();
    private Biz Admin => new(Store, Store.Query(data => data.Users.First(user => user.Role == UserRole.Admin)), _site.Services);

    /// <summary>MATBU_SHOTS_DATA: a place of its own for the files, whose path may stand in a picture.</summary>
    public string Folder(string name) => Path.Combine(Environment.GetEnvironmentVariable("MATBU_SHOTS_DATA") is { Length: > 0 } data ? data : Path.Combine(_root, "daten"), name);

    public string Write(string path, int length)
    {
        var file = Folder(path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file, RandomNumberGenerator.GetBytes(length));
        return file;
    }

    /// <summary>The program of the computer, with the same files each time.</summary>
    public MatBuApp Start(string computer = "client") => new(new AppPaths(Path.Combine(_root, computer)) { IsSeparate = true }, "test", Way);

    public void LoseKeys() => Directory.Delete(Path.Combine(_root, "client", "keys"), recursive: true);

    public void Confirm(string code) => DesktopLogic.Connect(Admin, code);

    public void DisconnectAll()
    {
        foreach (var id in Store.Query(data => data.DesktopDevices.Select(device => device.Id).ToList())) DesktopLogic.DisconnectAsync(Admin, id).GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _site.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The way to MatBu, which can break.</summary>
    public sealed class Line(HttpMessageHandler inner) : DelegatingHandler(inner)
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
