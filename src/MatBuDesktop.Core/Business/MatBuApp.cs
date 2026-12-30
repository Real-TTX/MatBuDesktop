using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatBuDesktop.Core.Server;

namespace MatBuDesktop.Core.Business;

/// <summary>Everything one running MatBu shares: its files, its connection and its log.</summary>
public sealed class MatBuApp : IDisposable
{
    private readonly ILoggerFactory _logs;
    private readonly TokenStore _tokens;
    private readonly HttpClient _http;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, JsonFile<BackupState>> _states = [];

    public MatBuApp(AppPaths paths, string version, HttpMessageHandler? handler = null, TimeProvider? time = null)
    {
        (Paths, Version, Time) = (paths, version, time ?? TimeProvider.System);
        _logs = LoggerFactory.Create(logging => logging.AddProvider(new FileLog(paths.LogFolder)));
        _tokens = new TokenStore(paths);
        Keys = new KeyStore(paths);
        // Whoever asks sets the limits: a block over a slow line takes its time.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), ConnectTimeout = TimeSpan.FromSeconds(15) }) { Timeout = Timeout.InfiniteTimeSpan };
        Settings = new JsonFile<AppSettings>(paths.SettingsFile);
        Repositories = new FolderRepositories(paths.DataFolder, Keys, _logs, Time);
    }

    /// <summary>What people call this computer; MATBU_COMPUTER_NAME gives it another one, for example for pictures.</summary>
    public static string ComputerName { get; } = Environment.GetEnvironmentVariable("MATBU_COMPUTER_NAME") is { Length: > 0 } name ? name : Environment.MachineName.Split('.')[0];

    public AppPaths Paths { get; }
    public string Version { get; }
    public TimeProvider Time { get; }
    public JsonFile<AppSettings> Settings { get; }
    /// <summary>Of the encrypted targets.</summary>
    public KeyStore Keys { get; }
    internal FolderRepositories Repositories { get; }

    public BackupJob? FindJob(string id) => Settings.Read().Jobs.FirstOrDefault(job => job.Id == id);
    public JsonFile<BackupState> StateOf(string jobId) => _states.GetOrAdd(jobId, id => new JsonFile<BackupState>(Path.Combine(Paths.DataFolder, "jobs", id + ".json")));
    public BackupPlace PlaceOf(BackupJob job) => job.IsLocal ? new FolderPlace(this, job) : new ServerPlace(this);
    /// <summary>
    /// For the lists of files a backup keeps on this computer. With an encrypted target none of them is readable, also of the other jobs: they are about the same files. Null without one.
    /// </summary>
    internal MatBu.Services.Repository.RepositoryKey? StateKeyFor(BackupJob job) => job.IsEncrypted ? Keys.Find(job.KeyId)
        : Settings.Read().Jobs.Where(item => item.IsEncrypted).Select(item => Keys.Find(item.KeyId)).FirstOrDefault(key => key is not null)?.ForState();
    /// <summary>Also while the token lies in a closed keyring: a page asks nobody for the password of that.</summary>
    public bool IsConnected => Settings.Read().Server.Length > 0 && (_tokens.IsLocked || _tokens.Read() is not null);

    public ILogger<T> LogFor<T>() => _logs.CreateLogger<T>();

    /// <summary>What MatBu shows about this computer.</summary>
    public object Describe() => new
    {
        deviceName = ComputerName,
        platform = OperatingSystem.IsMacOS() ? "macos" : OperatingSystem.IsLinux() ? "linux" : "windows",
        systemVersion = OperatingSystem.IsMacOS() ? "macOS " + Environment.OSVersion.Version.ToString(2) : RuntimeInformation.OSDescription.Replace("Microsoft ", ""),
        appVersion = Version
    };

    public MatBuClient Client()
    {
        if (Settings.Read().Server is not { Length: > 0 } server) throw new NotConnectedException();
        if (_tokens.Read() is { } token) return ClientFor(server, token);
        throw _tokens.IsLocked ? new KeyMissingException(server, isKeyringLocked: true) : (Exception)new NotConnectedException();
    }

    /// <summary>Connects this computer: <paramref name="show"/> gets the address to open and the code to compare, then the person decides in the browser.</summary>
    public async Task ConnectAsync(string server, Func<PairingStart, Task> show, CancellationToken cancellationToken)
    {
        server = MatBuClient.Normalize(server);
        var client = ClientFor(server, null);
        if ((await client.InfoAsync(cancellationToken)).App != "MatBu") throw new ArgumentException(T("Unter dieser Adresse antwortet kein MatBu.", "No MatBu answers at this address."));
        var start = await client.StartPairingAsync(Describe(), cancellationToken);
        await show(start);
        PairingResult? result;
        while ((result = await client.PollAsync(start.DeviceCode, cancellationToken)) is null) await Task.Delay(TimeSpan.FromSeconds(Math.Max(1, start.Interval)), cancellationToken);
        _tokens.Save(result.Token);
        Settings.Update(settings => settings with { Server = server, AccountName = result.AccountName });
    }

    /// <summary>The backups stay at the server. Without a line the token is forgotten here all the same.</summary>
    public async Task DisconnectAsync(CancellationToken cancellationToken)
    {
        try { await (await Task.Run(Client, cancellationToken)).DisconnectAsync(cancellationToken); }
        catch (Exception exception) when (exception is HttpRequestException or MatBuException or NotConnectedException or KeyMissingException) { LogFor<MatBuApp>().LogWarning("MatBu was not told about the disconnecting: {Reason}", exception.Message); }
        _tokens.Delete();
        Settings.Update(settings => settings with { Server = "", AccountName = "" });
    }

    private MatBuClient ClientFor(string server, string? token) => new(_http, server, token, LogFor<MatBuClient>());

    public void Dispose()
    {
        _http.Dispose();
        _logs.Dispose();
    }
}

public sealed class NotConnectedException() : Exception(T("Dieser Computer ist mit keinem MatBu verbunden.", "This computer is not connected to a MatBu."));
