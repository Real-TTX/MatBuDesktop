namespace MatBuDesktop.Core.Models;

/// <summary>What the person has set on this computer. Where the backups go, how much and for how long is decided at the server.</summary>
public sealed record AppSettings
{
    /// <summary>The address of MatBu; empty as long as this computer is not connected.</summary>
    public string Server { get; init; } = "";
    public string AccountName { get; init; } = "";
    /// <summary>Full paths of this computer.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
    /// <summary>Folders and files inside of them that are left out, as full paths.</summary>
    public IReadOnlyList<string> Excluded { get; init; } = [];
    /// <summary>How long after a backup the next one starts by itself; 0 = only by hand.</summary>
    public int EveryHours { get; init; } = 4;
    /// <summary>"de", "en" or empty for the language of the system.</summary>
    public string Language { get; init; } = "";
}

/// <summary>What has to survive a restart. A run keeps its number until MatBu has the whole version, so it goes on instead of beginning again.</summary>
public sealed record BackupState
{
    public string RunId { get; init; } = "";
    public DateTimeOffset? LastBackup { get; init; }
    public string LastError { get; init; } = "";
    /// <summary>The person stopped it; nothing starts by itself until they go on.</summary>
    public bool IsPaused { get; init; }
}
