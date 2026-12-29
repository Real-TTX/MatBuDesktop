namespace MatBuDesktop.Core.Infrastructure;

/// <summary>
/// Where MatBu keeps its own files: settings, the state of an interrupted backup and the logs. Never backed up files.
///   Windows: %LocalAppData%\MatBu
///   macOS:   ~/Library/Application Support/MatBu
/// </summary>
public sealed class AppPaths(string dataFolder)
{
    /// <summary>Points MatBu to a folder of its own (tests, trying it out).</summary>
    public const string DataVariable = "MATBU_DATA_DIR";

    public string DataFolder { get; } = Path.GetFullPath(dataFolder);
    public string SettingsFile => Path.Combine(DataFolder, "settings.json");
    public string LogFolder => Path.Combine(DataFolder, "logs");

    /// <summary>True when somebody pointed MatBu to a folder of its own: its token lies there as well.</summary>
    public bool IsSeparate { get; init; }

    public static AppPaths Find()
    {
        if (Environment.GetEnvironmentVariable(DataVariable) is { Length: > 0 } folder) return new AppPaths(folder) { IsSeparate = true };
        if (OperatingSystem.IsLinux())
        {
            // Only the person may look into it: what others make under Linux is open to everybody.
            var own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "MatBu");
            Directory.CreateDirectory(own, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return new AppPaths(own);
        }
        return new AppPaths(OperatingSystem.IsMacOS()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "MatBu")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MatBu"));
    }
}
