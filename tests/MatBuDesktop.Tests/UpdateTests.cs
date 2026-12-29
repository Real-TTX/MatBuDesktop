using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace MatBuDesktop.Tests;

public sealed class UpdateTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "matbu-client-" + Guid.NewGuid().ToString("N"))).FullName;
    private readonly Feed _feed = new();

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private Updates At(int build, string channel = "release") => new(new AppPaths(_root) { IsSeparate = true }, new HttpClient(_feed), channel, build, NullLogger.Instance);

    [Fact]
    public async Task Only_a_released_version_looks_and_only_a_higher_number_counts()
    {
        _feed.Put(7, "sieben");
        Assert.Equal("0.1.7", (await At(6).FindAsync(default))!.Version);
        Assert.Null(await At(7).FindAsync(default));
        Assert.Null(await At(8).FindAsync(default));
        var asked = _feed.Count;
        Assert.Null(await At(1, "nightly").FindAsync(default));
        Assert.Null(await At(0, "local").FindAsync(default));
        Assert.Equal(asked, _feed.Count);
        _feed.Put(9, "neun", channel: "nightly");
        Assert.Null(await At(6).FindAsync(default));
        _feed.Put(9, "neun", file: "../MatBuSetup.exe");
        Assert.Null(await At(6).FindAsync(default));
        _feed.IsAway = true;
        await Assert.ThrowsAsync<HttpRequestException>(() => At(6).FindAsync(default));
    }

    [Fact]
    public async Task A_package_that_is_replaced_while_it_loads_is_loaded_again_and_a_wrong_one_is_never_used()
    {
        _feed.Put(7, "sieben");
        Assert.Equal("sieben", File.ReadAllText((await At(6).LoadAsync(default))!));
        // Between the list and the package a new release has come.
        _feed.AfterManifest = () => _feed.Put(8, "acht");
        Assert.Equal("acht", File.ReadAllText((await At(6).LoadAsync(default))!));
        _feed.Put(9, "neun", sum: new string('0', 64));
        await Assert.ThrowsAsync<IOException>(() => At(6).LoadAsync(default));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "updates")));
        Assert.Null(await At(9).LoadAsync(default));
    }

    [Fact]
    public async Task A_version_whose_installation_failed_is_never_installed_again_without_asking()
    {
        _feed.Put(7, "sieben");
        var found = (await At(6).FindAsync(default))!;
        if (OperatingSystem.IsWindows()) Assert.True(At(6).MayInstallItself(found)); // on a Mac the test host is no app that could be replaced
        At(6).RememberAttempt(7);
        At(6).CleanUp(); // what every start does first
        Assert.False(At(6).MayInstallItself(found));
        _feed.Put(8, "acht");
        if (OperatingSystem.IsWindows()) Assert.True(At(6).MayInstallItself((await At(6).FindAsync(default))!)); // the next one gets its own try
    }

    [Fact]
    public void An_app_is_replaced_only_where_this_person_may_write()
    {
        var bundle = Path.Combine(_root, "MatBu.app");
        Assert.True(Updates.CanReplace(bundle, _ => true));
        Assert.False(Updates.CanReplace(bundle, path => path != _root));
        Assert.False(Updates.CanReplace(bundle, path => path != bundle));
        Assert.False(Updates.CanReplace(null, _ => true));
    }

    [Fact]
    public async Task On_a_Mac_the_new_app_takes_the_place_of_the_old_one_and_a_broken_one_does_not()
    {
        Assert.Equal("/Applications/MatBu.app", Updates.BundleOf("/Applications/MatBu.app/Contents/MacOS/MatBu"));
        Assert.Null(Updates.BundleOf("/usr/local/bin/matbu"));
        if (!OperatingSystem.IsMacOS()) return;
        var bundle = App(Path.Combine(_root, "Programme"), "alt");
        await RunAsync("/usr/bin/ditto", "-c", "-k", "--keepParent", App(Path.Combine(_root, "neu"), "neu"), Path.Combine(_root, "neu.zip"));
        Directory.CreateDirectory(Path.Combine(_root, "updates"));
        File.WriteAllText(Path.Combine(_root, "kaputt.zip"), "kein Archiv");
        foreach (var (package, expected) in new[] { ("kaputt.zip", "alt"), ("neu.zip", "neu") })
        {
            // Nothing is opened: the two are no programs. That "open" fails is no matter here.
            using (var process = Process.Start(new ProcessStartInfo("/bin/sh", At(6).ReplaceBundle(Path.Combine(_root, package), bundle, waitFor: int.MaxValue, withWindow: false)) { UseShellExecute = false })!) await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            Assert.Equal(expected, File.ReadAllText(Path.Combine(bundle, "Contents", "Resources", "wert.txt")));
            Assert.False(Directory.Exists(bundle + ".old"));
            Assert.False(File.Exists(Path.Combine(_root, package)));
        }

        string App(string folder, string value)
        {
            var app = Path.Combine(folder, "MatBu.app");
            Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
            Directory.CreateDirectory(Path.Combine(app, "Contents", "Resources"));
            File.WriteAllText(Path.Combine(app, "Contents", "Resources", "wert.txt"), value);
            File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"), "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundleIdentifier</key><string>info.schmoldt.matbu.test</string><key>CFBundleExecutable</key><string>MatBu</string></dict></plist>");
            File.Copy("/usr/bin/true", Path.Combine(app, "Contents", "MacOS", "MatBu"));
            RunAsync("/usr/bin/codesign", "--force", "--deep", "--sign", "-", app).GetAwaiter().GetResult();
            return app;
        }
    }

    /// <summary>launchd kills the process group of a job that ends (MatBu started at sign-in), the login window sends SIGTERM to what a program of the Dock leaves.</summary>
    [Fact]
    public async Task On_a_Mac_the_script_of_an_update_has_its_own_process_group_and_ignores_the_end_signal()
    {
        if (!OperatingSystem.IsMacOS()) return;
        Directory.CreateDirectory(_root);
        string script = Path.Combine(_root, "anna's script.sh"), answer = Path.Combine(_root, "answer");
        await File.WriteAllTextAsync(script, "kill -TERM $$\necho $$ $(ps -o pgid= -p $$) > \"$1.new\"; mv \"$1.new\" \"$1\"\n");
        Updates.StartDetached([script, answer]);
        for (var waited = Stopwatch.StartNew(); !File.Exists(answer) && waited.Elapsed < TimeSpan.FromSeconds(20);) await Task.Delay(50);
        var ids = (await File.ReadAllTextAsync(answer)).Split(' ', StringSplitOptions.TrimEntries);
        Assert.Equal(ids[0], ids[1]);
    }

    private static async Task RunAsync(string program, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false })!;
        await process.WaitForExitAsync().ConfigureAwait(false);
        Assert.Equal(0, process.ExitCode);
    }

    /// <summary>The address where the last release lies.</summary>
    private sealed class Feed : HttpMessageHandler
    {
        private string _manifest = "", _package = "";
        public bool IsAway { get; set; }
        public int Count { get; private set; }
        public Action? AfterManifest { get; set; }

        public void Put(int build, string content, string channel = "release", string file = "MatBuSetup.exe", string? sum = null)
        {
            _package = content;
            var package = new { file, sha256 = sum ?? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant() };
            _manifest = JsonSerializer.Serialize(new { version = "0.1." + build, channel, buildNumber = build, setup = "MatBuSetup.exe", packages = new Dictionary<string, object> { [Updates.Platform] = package } });
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            if (IsAway) throw new HttpRequestException("away");
            var isManifest = request.RequestUri!.AbsolutePath.EndsWith(Updates.Manifest, StringComparison.Ordinal);
            var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(isManifest ? _manifest : _package) };
            if (isManifest && AfterManifest is { } then)
            {
                AfterManifest = null;
                then();
            }
            return Task.FromResult(answer);
        }
    }
}
