namespace MatBuDesktop.Core.Models;

/// <summary>What the person has set on this computer.</summary>
public sealed record AppSettings
{
    /// <summary>The address of MatBu; empty as long as this computer is not connected to one.</summary>
    public string Server { get; init; } = "";
    public string AccountName { get; init; } = "";
    public IReadOnlyList<BackupJob> Jobs { get; init; } = [];
    /// <summary>"de", "en" or empty for the language of the system.</summary>
    public string Language { get; init; } = "";
    /// <summary>"light", "dark" or empty for the one of the system.</summary>
    public string Theme { get; init; } = "";
    public bool UpdatesItself { get; init; } = true;
    public bool IsMenuFolded { get; init; }
    public WindowPlace? Window { get; init; }
}

/// <summary>Where the window was, in the words of MatDesktop.</summary>
public sealed record WindowPlace(int? X, int? Y, double Width, double Height, string Mode = "Normal");

public enum TargetKind { Folder, Share, Server }

/// <summary>What is backed up, where to and how often.</summary>
public sealed record BackupJob
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public string Name { get; init; } = "";
    /// <summary>A folder, a drive or a share as the target; empty = the connected MatBu, which then decides about room and retention.</summary>
    public string Target { get; init; } = "";
    /// <summary>The person called the target a network share: on a Mac its path does not say so.</summary>
    public bool IsShare { get; init; }
    /// <summary>Full paths of this computer.</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
    /// <summary>Folders and files inside of them that are left out, as full paths.</summary>
    public IReadOnlyList<string> Excluded { get; init; } = [];
    /// <summary>How long after a backup the next one starts by itself; 0 = only by hand.</summary>
    public int EveryHours { get; init; } = 4;
    /// <summary>Only for a target of its own: versions older than this go, but never the last <see cref="KeepAtLeast"/>; 0 = everything stays.</summary>
    public int KeepDays { get; init; } = 90;
    public int KeepAtLeast { get; init; } = 3;
    /// <summary>Only for a target of its own: the id of the key its backups are encrypted with; empty = whoever has the target can read them. Settled when the target is added.</summary>
    public string KeyId { get; init; } = "";

    public bool IsEncrypted => KeyId.Length > 0;
    public bool IsLocal => Target.Length > 0;
    /// <summary>The same folder. That a share has two names nobody notices here, but its backups are the same.</summary>
    public bool IsSamePlace(BackupJob other) => IsLocal && other.IsLocal && Business.ComputerPaths.IsSame(Target, other.Target);
    public TargetKind Kind => !IsLocal ? TargetKind.Server : IsShare || Target.StartsWith(@"\\", StringComparison.Ordinal) ? TargetKind.Share : TargetKind.Folder;
}

/// <summary>What has to survive a restart, per job. A run keeps its number until the whole version is there, so it goes on instead of beginning again.</summary>
public sealed record BackupState
{
    public string RunId { get; init; } = "";
    public DateTimeOffset? LastBackup { get; init; }
    public string LastError { get; init; } = "";
    /// <summary>The person stopped it; nothing starts by itself until they go on.</summary>
    public bool IsPaused { get; init; }
    /// <summary>Only for a target of its own: the repository of the backups so far, so another drive with the same letter is not taken for it.</summary>
    public string RepositoryId { get; init; } = "";
    public string RepositoryFolder { get; init; } = "";
    /// <summary>A large part of the files was suddenly gone: no old version is deleted until the person has looked.</summary>
    public bool IsHeld { get; init; }
    public DateTimeOffset? LastTidied { get; init; }
    /// <summary>Of everything in the repository, as of the last run.</summary>
    public long UsedBytes { get; init; }
    /// <summary>The last version is not whole.</summary>
    public bool IsDamaged { get; init; }
    /// <summary>Something could not be restored: the next run reads the whole repository again.</summary>
    public bool IsDoubtful { get; init; }
}
