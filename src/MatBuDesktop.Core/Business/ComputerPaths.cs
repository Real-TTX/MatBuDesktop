namespace MatBuDesktop.Core.Business;

/// <summary>
/// The names of files in a version. A version holds everything of a computer, so on Windows the drive is the first folder: C:\Users\Anna is "C/Users/Anna".
/// On a Mac there is one tree, and /Users/anna is "Users/anna".
/// </summary>
public static class ComputerPaths
{
    public static string ToBackup(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!OperatingSystem.IsWindows()) return full.TrimStart('/');
        if (full.Length < 2 || full[1] != ':' || !char.IsAsciiLetter(full[0]))
            throw new ArgumentException(T($"„{path}“ liegt im Netzwerk. MatBu sichert nur Laufwerke dieses Computers.", $"“{path}” is on the network. MatBu only backs up drives of this computer."), nameof(path));
        return (char.ToUpperInvariant(full[0]) + full[2..].Replace('\\', '/')).TrimEnd('/');
    }

    /// <summary>The place a path of a version comes from; null when this computer cannot have such a place (it comes from the other system).</summary>
    public static string? ToLocal(string path)
    {
        if (!OperatingSystem.IsWindows()) return "/" + path;
        return DriveOf(path) is not { } drive ? null : drive + ":\\" + (path.Length > 2 ? path[2..].Replace('/', '\\') : "");
    }

    public static string? DriveOf(string path) => path.Length > 0 && path[0] is >= 'A' and <= 'Z' && (path.Length == 1 || path[1] == '/') ? path[..1] : null;

    /// <summary>For places on this computer or in the network: the folder itself or something in it.</summary>
    public static bool IsInside(string path, string folder)
    {
        var (inner, outer) = (Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)));
        for (var at = inner; at is not null; at = Path.GetDirectoryName(at)) if (string.Equals(at, outer, OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    public static bool IsSame(string path, string other) => IsInside(path, other) && IsInside(other, path);

    public static bool IsWithin(string path, string folder) =>
        path.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && (path.Length == folder.Length || folder.Length == 0 || path[folder.Length] == '/');
}
