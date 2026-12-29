using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using MatBu.Services.Repository;

namespace MatBuDesktop.Core.Server;

public sealed record ServerInfo(string App, string Version, int Api);
public sealed record PairingStart(string DeviceCode, string UserCode, string VerificationUrl, int Interval, int ExpiresIn);
public sealed record PairingResult(string Token, string AccountName);
public sealed record ServerStatus(string AccountName, long ComputerId, long UsedBytes, long LimitBytes, string? Obstacle, DateTimeOffset? LastBackup, bool IsHeld);
public sealed record RunStart(string State, string SessionId, string Group, string RepositoryId, long UsedBytes, long LimitBytes, int RetentionDays, int KeepAtLeast);
public sealed record RunProgress(string Phase, long BytesRead, long BytesDone, long BytesStored, long TotalBytes);
public sealed record RunEnd(string Outcome, string Reason = "", string Detail = "", IReadOnlyList<string>? Warnings = null, long WarningCount = 0, long GoneFiles = 0);
/// <param name="Id">Only the place it comes from knows what it means.</param>
public sealed record BackupVersion(string Id, DateTimeOffset Date, long Bytes, long StoredBytes, long Warnings, bool IsDamaged = false);
public sealed record Computer(string Id, string Name, string Platform, bool IsThis, IReadOnlyList<BackupVersion> Versions)
{
    /// <summary>Encrypted, and the key is missing here: more than the name is not known.</summary>
    public bool IsLocked { get; init; }
}

/// <summary>MatBu has answered, and the answer is no. <see cref="Exception.Message"/> is its sentence for the person.</summary>
public sealed class MatBuException(string code, string message, HttpStatusCode status) : Exception(message)
{
    public string Code { get; } = code;
    /// <summary>The computer has been disconnected at the server; nothing goes on before it is connected again.</summary>
    public bool IsDisconnected => status == HttpStatusCode.Unauthorized;
    /// <summary>The target does not answer or the server is busy: the same request may work later.</summary>
    public bool IsTemporary => status is HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout or HttpStatusCode.TooManyRequests or HttpStatusCode.InternalServerError;
}

/// <summary>The interface of MatBu for computers (/api/desktop/v1).</summary>
public sealed class MatBuClient(HttpClient http, string server, string? token, ILogger logger)
{
    private const string Base = "/api/desktop/v1/";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _server = Normalize(server);

    /// <summary>What a person types, as an address: without a scheme it is https.</summary>
    public static string Normalize(string address)
    {
        var text = address.Trim().TrimEnd('/');
        if (!text.Contains("://", StringComparison.Ordinal)) text = "https://" + text;
        return Uri.TryCreate(text, UriKind.Absolute, out var url) && url.Scheme is "https" or "http" && url.Host.Length > 0
            ? url.GetLeftPart(UriPartial.Path).TrimEnd('/') : throw new ArgumentException(T("Das ist keine gültige Adresse.", "This is not a valid address."), nameof(address));
    }

    public Task<ServerInfo> InfoAsync(CancellationToken cancellationToken) => SendAsync<ServerInfo>(HttpMethod.Get, "info", null, cancellationToken);

    public Task<PairingStart> StartPairingAsync(object computer, CancellationToken cancellationToken) => SendAsync<PairingStart>(HttpMethod.Post, "device/start", computer, cancellationToken);

    /// <returns>Null as long as nobody has said yes.</returns>
    public async Task<PairingResult?> PollAsync(string deviceCode, CancellationToken cancellationToken)
    {
        try { return await SendAsync<PairingResult>(HttpMethod.Post, "device/poll", new { deviceCode }, cancellationToken); }
        catch (MatBuException exception) when (exception.Code == "authorization_pending") { return null; }
    }

    public Task DisconnectAsync(CancellationToken cancellationToken) => SendAsync(HttpMethod.Delete, "device", null, cancellationToken);
    public Task<ServerStatus> HelloAsync(object computer, CancellationToken cancellationToken) => SendAsync<ServerStatus>(HttpMethod.Post, "hello", computer, cancellationToken);
    public Task<RunStart> StartRunAsync(string runId, CancellationToken cancellationToken) => SendAsync<RunStart>(HttpMethod.Post, "runs", new { runId }, cancellationToken);
    public Task FinishAsync(string runId, RunEnd end, CancellationToken cancellationToken) => SendAsync(HttpMethod.Post, $"runs/{runId}/finish", end, cancellationToken);
    public async Task<List<Computer>> ComputersAsync(CancellationToken cancellationToken) =>
        [.. (await SendAsync<List<ServerComputer>>(HttpMethod.Get, "computers", null, cancellationToken)).Select(item => new Computer(Text(item.Id), item.Name, item.Platform, item.IsThis,
            [.. item.Versions.Select(version => new BackupVersion(Text(version.Id), version.Date, version.Bytes, version.StoredBytes, version.Warnings))]))];

    private static string Text(long number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private sealed record ServerVersion(long Id, DateTimeOffset Date, long Bytes, long StoredBytes, long Warnings);
    private sealed record ServerComputer(long Id, string Name, string Platform, bool IsThis, IReadOnlyList<ServerVersion> Versions);

    /// <returns>True when the run was cancelled at the server.</returns>
    public async Task<bool> ReportAsync(string runId, RunProgress progress, CancellationToken cancellationToken) =>
        (await SendAsync<JsonElement>(HttpMethod.Post, $"runs/{runId}/progress", progress, cancellationToken)).GetProperty("cancel").GetBoolean();

    public async Task<(string SessionId, string VersionId)> OpenVersionAsync(string version, CancellationToken cancellationToken)
    {
        var answer = await SendAsync<JsonElement>(HttpMethod.Post, $"versions/{Uri.EscapeDataString(version)}/session", null, cancellationToken);
        return (answer.GetProperty("sessionId").GetString()!, answer.GetProperty("versionId").GetString()!);
    }

    /// <summary>The repository behind MatBu. It repeats what a broken line has swallowed for as long as <paramref name="patience"/>.</summary>
    public Task<IRepositorySession> OpenSessionAsync(string sessionId, TimeSpan patience, CancellationToken cancellationToken) =>
        PrimaryRepositoryTransport.OpenAsync(http, _server, token ?? "", sessionId, logger, cancellationToken, new RepositoryConnectionOptions { Patience = patience }, isComputer: true);

    private async Task SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await AskAsync(method, path, body, cancellationToken);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var response = await AskAsync(method, path, body, cancellationToken);
        try { return (await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken))!; }
        catch (JsonException) { throw NotMatBu(response.StatusCode); }
    }

    private async Task<HttpResponseMessage> AskAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(100));
        using var request = new HttpRequestMessage(method, _server + Base + path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = JsonContent.Create(body, options: Json);
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, limit.Token); }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested) { throw new HttpRequestException(T("MatBu antwortet nicht.", "MatBu does not answer."), exception); }
        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            try
            {
                var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json, cancellationToken);
                throw new MatBuException(problem.GetProperty("code").GetString() ?? "", problem.GetProperty("error").GetString() ?? "", response.StatusCode);
            }
            catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or NotSupportedException) { throw NotMatBu(response.StatusCode); }
        }
    }

    private static MatBuException NotMatBu(HttpStatusCode status) =>
        new("unknown", T($"Unter dieser Adresse antwortet kein MatBu, das Computer sichern kann (HTTP {(int)status}).", $"No MatBu that backs up computers answers at this address (HTTP {(int)status})."), status);
}
