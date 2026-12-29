using System.Diagnostics;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using MatBuDesktop.Core.Infrastructure;
using Microsoft.Extensions.Logging;

namespace MatBuDesktop.Core.Business;

public sealed record UpdatePackage(string File, string Sha256);

/// <summary>"matbu-update.json" beside the packages of the last release. MatLauncher reads the same file.</summary>
public sealed record UpdateManifest(string Version, string Channel, int BuildNumber, Dictionary<string, UpdatePackage> Packages);

/// <summary>
/// New versions of MatBu itself, from the releases at GitHub. Only a released MatBu looks for them, and not one that MatLauncher keeps up to date.
/// </summary>
public sealed class Updates(AppPaths paths, HttpClient http, string channel, int build, ILogger logger)
{
    public const string Repository = "Real-TTX/MatBuDesktop", Channel = "release", Manifest = "matbu-update.json";
    private static readonly string Feed = $"https://github.com/{Repository}/releases/download/{Channel}-channel/";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static string Platform { get; } = (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsLinux() ? "linux-" : "osx-") + (OperatingSystem.IsMacOS() && RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "arm64" : "x64");

    private int _loadedBuild;

    private string Folder => Path.Combine(paths.DataFolder, "updates");

    /// <summary>Beside the folder of the updates, which is emptied at every start.</summary>
    private string AttemptFile => Path.Combine(paths.DataFolder, "update-attempt");

    /// <summary>
    /// Whether the update may be installed without asking: MatBu can replace itself, and this build was not tried before. A MatBu that comes back as the old one would else load the same package
    /// again, end itself again, and so on.
    /// </summary>
    public bool MayInstallItself(UpdateManifest found) => CanReplaceThis && !WasAttempted(found.BuildNumber);

    private bool WasAttempted(int number)
    {
        try { return File.Exists(AttemptFile) && File.ReadAllText(AttemptFile).Trim() == number.ToString(System.Globalization.CultureInfo.InvariantCulture); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Before the installation starts: whatever stops it leaves the old build, which finds this number again.</summary>
    internal void RememberAttempt(int number) => File.WriteAllText(AttemptFile, number.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static bool CanReplaceThis => OperatingSystem.IsLinux() ? LinuxApp.Current is not null : !OperatingSystem.IsMacOS() || CanReplace(BundleOf(Environment.ProcessPath), IsWritable);

    /// <summary>Whether this person may replace the bundle: not one an administrator installed for them, nor one that runs from the disk image.</summary>
    internal static bool CanReplace(string? bundle, Func<string, bool> isWritable) =>
        bundle is not null && Path.GetDirectoryName(bundle) is { Length: > 0 } folder && isWritable(folder) && isWritable(bundle);

    /// <summary>What the system answers for this person: rights, access lists and read-only volumes. Nothing is written to find out.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("macos")]
    private static bool IsWritable(string path) => Access(path, 2) == 0; // W_OK

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "access")]
    private static extern int Access([System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.LPUTF8Str)] string path, int mode);

    /// <returns>Null when this one is the newest.</returns>
    public async Task<UpdateManifest?> FindAsync(CancellationToken cancellationToken)
    {
        if (channel != Channel) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            var found = await http.GetFromJsonAsync<UpdateManifest>(Feed + Manifest, Json, limit.Token);
            return found is { Channel: Channel, Packages: not null } && found.BuildNumber > build && found.Packages.GetValueOrDefault(Platform) is { } package && IsSafe(package) ? found : null;
        }
        catch (JsonException exception) { throw new HttpRequestException(exception.Message, exception); }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested) { throw new HttpRequestException(exception.Message, exception); }
    }

    /// <summary>
    /// The package of the newest version, compared with its checksum. Every release puts its files at the same address, so what was found hours ago may be replaced by
    /// now, even while it is being loaded: the list is read again each time.
    /// </summary>
    /// <returns>Null when there is nothing newer any more.</returns>
    public async Task<string?> LoadAsync(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsMacOS() && BundleOf(Environment.ProcessPath) is not null && !CanReplaceThis)
            throw new IOException(T("MatBu darf sich hier nicht ersetzen: die neue Version von GitHub laden und in „Programme“ ziehen.", "MatBu can’t replace itself here: download the new version from GitHub and drag it to Applications."));
        for (var attempt = 1; ; attempt++)
        {
            if (await FindAsync(cancellationToken) is not { } found) return null;
            var package = found.Packages[Platform];
            Directory.CreateDirectory(Folder);
            var file = Path.Combine(Folder, package.File);
            using (var response = await http.GetAsync(Feed + package.File, HttpCompletionOption.ResponseHeadersRead, cancellationToken))
            {
                response.EnsureSuccessStatusCode();
                await using var target = File.Create(file);
                await response.Content.CopyToAsync(target, cancellationToken);
            }
            await using (var content = File.OpenRead(file))
                if (Convert.ToHexString(await SHA256.HashDataAsync(content, cancellationToken)).Equals(package.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    _loadedBuild = found.BuildNumber;
                    return file;
                }
            File.Delete(file);
            logger.LogWarning("The package of {Version} is not what its list says", found.Version);
            if (attempt == 3) throw new IOException(T("Das Update ist beschädigt angekommen. MatBu versucht es später noch einmal.", "The update arrived damaged. MatBu tries again later."));
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
        }
    }

    /// <summary>What an update has left behind.</summary>
    public void CleanUp()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The new version takes the place of this one and starts again. On Windows it ends this one itself; on a Mac it waits for the end of it.</summary>
    public void Start(string package, bool withWindow)
    {
        logger.LogInformation("Updating with {Package}", package);
        RememberAttempt(_loadedBuild);
        if (OperatingSystem.IsWindows())
            Process.Start(new ProcessStartInfo(package, withWindow ? [Installation.Update, Installation.Show] : [Installation.Update]) { UseShellExecute = false, WorkingDirectory = Folder })?.Dispose();
        else if (OperatingSystem.IsLinux()) LinuxApp.StartReplacement(package, Folder, Path.Combine(paths.LogFolder, "update.log"), withWindow ? "" : Autostart.Argument);
        else StartDetached(ReplaceBundle(package, BundleOf(Environment.ProcessPath!) ?? throw new InvalidOperationException("MatBu does not run as an app."), Environment.ProcessId, withWindow));
    }

    /// <summary>"/Applications/MatBu.app" of the program inside of it.</summary>
    public static string? BundleOf(string? program) => program?.IndexOf(".app/Contents/MacOS/", StringComparison.Ordinal) is > 0 and var at ? program[..(at + 4)] : null;

    /// <summary>
    /// Starts a script so that it outlives MatBu. macOS ends what a program leaves behind: started at sign-in, MatBu is the job of a LaunchAgent, and launchd kills the rest of its process group (the
    /// update was never installed and MatBu stayed away until the next sign-in); after a program of the Dock the login window sends SIGTERM about a second later. So the script gets a process group of
    /// its own ("set -m"; bash by name: dash and zsh cannot do that without a terminal) and ignores SIGTERM. When the shell has ended, the script is on its own.
    /// </summary>
    internal static void StartDetached(string[] script)
    {
        using var shell = Process.Start(new ProcessStartInfo("/bin/bash", ["-c", "trap '' TERM; set -m; /bin/sh \"$@\" </dev/null >/dev/null 2>&1 &", "bash", .. script]) { UseShellExecute = false })!;
        shell.WaitForExit();
    }

    /// <summary>Writes the script that puts the new app in the place of the old one: the old one stays until then, and comes back when that does not work.</summary>
    /// <returns>The script and its arguments.</returns>
    internal string[] ReplaceBundle(string package, string bundle, int waitFor, bool withWindow)
    {
        var script = Path.Combine(Folder, "update.sh");
        File.WriteAllText(script, """
            #!/bin/sh
            package="$1"; bundle="$2"; new="$(dirname "$1")/new"
            for i in $(seq 1 300); do kill -0 "$3" 2>/dev/null || break; sleep 0.2; done
            rm -rf "$new" "$bundle.old"
            if /usr/bin/ditto -x -k "$package" "$new" && /usr/bin/codesign --verify --deep "$new/MatBu.app" && mv "$bundle" "$bundle.old"; then
              if /usr/bin/ditto "$new/MatBu.app" "$bundle"; then rm -rf "$bundle.old"; else rm -rf "$bundle"; mv "$bundle.old" "$bundle"; fi
            fi
            rm -rf "$new" "$package"
            [ -n "$4" ] && exec /usr/bin/open "$bundle" --args "$4"
            exec /usr/bin/open "$bundle"
            """.ReplaceLineEndings("\n") + "\n");
        return [script, package, bundle, waitFor.ToString(System.Globalization.CultureInfo.InvariantCulture), withWindow ? "" : Autostart.Argument];
    }

    private static bool IsSafe(UpdatePackage package) => package.File == Path.GetFileName(package.File) && package.Sha256.Length == 64
        && (package.File.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || package.File.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) || package.File.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)) && package.File.All(letter => char.IsAsciiLetterOrDigit(letter) || letter is '.' or '-' or '_');
}
