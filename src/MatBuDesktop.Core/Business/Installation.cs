using System.Diagnostics;
using System.Runtime.Versioning;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Platform;
using Microsoft.Win32;

namespace MatBuDesktop.Core.Business;

/// <summary>Where things go. Tests have places of their own.</summary>
public sealed record InstallPlaces(string ProgramFolder, string StartMenu, string Desktop, string UninstallKey, string? RunKey = null)
{
    public static InstallPlaces Default { get; } = new(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MatBu"),
        Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MatBu");
}

/// <summary>null = as it is, or on for a first installation.</summary>
public sealed record InstallChoices(bool? DesktopShortcut = null, bool? Autostart = null);

/// <summary>The Windows installation for one user, without administrator rights: a folder with one file, a shortcut, autostart and the entry in "Installed apps".</summary>
[SupportedOSPlatform("windows")]
public sealed class Installation(InstallPlaces places, string version, Func<bool> askToEnd)
{
    public const string Uninstall = "--uninstall", Quiet = "--quiet", Update = "--update", Start = "--start", Show = "--show";

    public string ProgramFolder => places.ProgramFolder;
    public string Executable => Path.Combine(places.ProgramFolder, "MatBu.exe");
    public Autostart Autostart => new(Executable, places.RunKey);
    private string StartMenuLink => Path.Combine(places.StartMenu, "MatBu.lnk");
    private string DesktopLink => Path.Combine(places.Desktop, "MatBu.lnk");

    public string? InstalledVersion
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(places.UninstallKey);
            return File.Exists(Executable) ? key?.GetValue("DisplayVersion") as string : null;
        }
    }

    public bool IsThis(string? path) => path is not null && string.Equals(Path.GetFullPath(path), Path.GetFullPath(Executable), StringComparison.OrdinalIgnoreCase);

    public void Install(string source, InstallChoices choices, Action<string> log)
    {
        var isUpdate = InstalledVersion is not null;
        EndRunning(log);
        Directory.CreateDirectory(places.ProgramFolder);
        if (!IsThis(source)) Retry(() => File.Copy(source, Executable, overwrite: true));
        log(T("Programm kopiert", "Program copied"));
        Link(StartMenuLink);
        if (choices.DesktopShortcut ?? (isUpdate ? File.Exists(DesktopLink) : true)) Link(DesktopLink); else File.Delete(DesktopLink);
        log(T("Verknüpfungen angelegt", "Shortcuts created"));
        Autostart.Set(choices.Autostart ?? (isUpdate ? Autostart.IsOn : true));
        using var key = Registry.CurrentUser.CreateSubKey(places.UninstallKey);
        foreach (var (name, value) in new Dictionary<string, object>
        {
            ["DisplayName"] = "MatBu", ["DisplayVersion"] = version, ["Publisher"] = "Matthias Schmoldt", ["DisplayIcon"] = Executable + ",0", ["InstallLocation"] = places.ProgramFolder,
            ["UninstallString"] = $"\"{Executable}\" {Uninstall}", ["QuietUninstallString"] = $"\"{Executable}\" {Uninstall} {Quiet}", ["URLInfoAbout"] = "https://github.com/Real-TTX/MatBuDesktop",
            ["NoModify"] = 1, ["NoRepair"] = 1, ["EstimatedSize"] = (int)(new FileInfo(Executable).Length / 1024), ["InstallDate"] = DateTime.Now.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)
        }) key.SetValue(name, value);
        log(isUpdate ? T("Update abgeschlossen", "Update finished") : T("Installation abgeschlossen", "Installation finished"));
    }

    /// <summary>The backups at MatBu always stay. With <paramref name="data"/> the connection and the settings of this computer go as well.</summary>
    public void Remove(MatBuApp? data, Action<string> log)
    {
        EndRunning(log);
        Autostart.Set(false);
        File.Delete(StartMenuLink);
        File.Delete(DesktopLink);
        log(T("Verknüpfungen und Autostart entfernt", "Shortcuts and autostart removed"));
        if (data is not null)
        {
            using var patience = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { data.DisconnectAsync(patience.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            data.Dispose();
            Retry(() => Directory.Delete(data.Paths.DataFolder, recursive: true));
            log(T("Verbindung und Einstellungen gelöscht", "Connection and settings deleted"));
        }
        Registry.CurrentUser.DeleteSubKeyTree(places.UninstallKey, throwOnMissingSubKey: false);
        // A program cannot delete its own file while it runs.
        if (IsThis(Environment.ProcessPath)) Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{places.ProgramFolder}\"") { CreateNoWindow = true, UseShellExecute = false })?.Dispose();
        else if (Directory.Exists(places.ProgramFolder)) Retry(() => Directory.Delete(places.ProgramFolder, recursive: true));
        log(T("Programm entfernt", "Program removed"));
    }

    public void StartInstalled(string arguments = "") => Process.Start(new ProcessStartInfo(Executable, arguments) { UseShellExecute = false, WorkingDirectory = places.ProgramFolder })?.Dispose();

    private void Link(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ShellLink.Write(path, Executable, places.ProgramFolder, T("Sichert die Ordner dieses Computers", "Backs up the folders of this computer"), Executable);
    }

    /// <summary>Asks the running MatBu to end and only then ends it by force. An interrupted backup goes on after the start.</summary>
    private void EndRunning(Action<string> log)
    {
        var running = Process.GetProcessesByName("MatBu").Where(process => process.Id != Environment.ProcessId && IsThis(FileOf(process))).ToList();
        if (running.Count == 0) return;
        log(T("Laufendes MatBu wird beendet", "Closing the running MatBu"));
        var isAsked = askToEnd();
        foreach (var process in running)
        {
            using (process)
            {
                if (isAsked && process.WaitForExit(TimeSpan.FromSeconds(15))) continue;
                try { process.Kill(); process.WaitForExit(TimeSpan.FromSeconds(10)); }
                catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    private static string? FileOf(Process process)
    {
        try { return process.MainModule?.FileName; }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>Virus scanners hold a file for a moment after its program has ended.</summary>
    private static void Retry(Action work)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { work(); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception exception) when (attempt < 10 && exception is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(500); }
        }
    }
}
