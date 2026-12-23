using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using MatBu.Services.Repository;

namespace MatBuDesktop.Core.Business;

/// <summary>The chosen folders of this computer as one source, whichever drives they are on.</summary>
public sealed class ComputerSource : ISnapshotSource
{
    // What a file system or a program puts down for itself; nobody misses it after a restore.
    private static readonly HashSet<string> Rubbish = new(StringComparer.OrdinalIgnoreCase)
        { "$RECYCLE.BIN", "System Volume Information", ".Trash", ".Trashes", ".Spotlight-V100", ".fseventsd", ".DocumentRevisions-V100", ".TemporaryItems", ".DS_Store", "Thumbs.db" };

    // RECALL_ON_DATA_ACCESS, RECALL_ON_OPEN: reading the file would fetch it from the cloud first.
    private const FileAttributes InCloud = (FileAttributes)0x400000 | (FileAttributes)0x40000;

    private readonly List<Drive> _drives;
    private readonly ConcurrentDictionary<string, bool> _inCloud = new();

    /// <param name="Prefix">"C", or "" where there are no drives.</param>
    private sealed record Drive(string Prefix, string Root, ISnapshotSource Source);

    public ComputerSource(string computer, IReadOnlyList<string> folders, IReadOnlyList<string> excluded)
    {
        var selection = Reduce(folders.Select(ComputerPaths.ToBackup));
        if (selection.Count == 0) throw new SnapshotSourceException(T("Es ist noch kein Ordner ausgewählt.", "No folder is chosen yet."));
        var left = Reduce(excluded.Select(ComputerPaths.ToBackup));
        Info = new SnapshotSourceInfo { Kind = "DesktopClient", Name = computer, Location = "", Selection = selection };
        _drives = OperatingSystem.IsWindows()
            ? [.. selection.GroupBy(path => path[..1]).OrderBy(group => group.Key, StringComparer.Ordinal).Select(group => Open(group.Key, group.Key + ":\\", [.. group]))]
            : [Open("", "/", selection)];

        Drive Open(string prefix, string root, IReadOnlyList<string> paths)
        {
            // A whole drive has no selection within itself.
            IReadOnlyList<string> within = paths.Contains(prefix) ? [] : [.. paths.Select(path => Cut(path, prefix))];
            return new Drive(prefix, root, new LocalFolderSource(root, within, Info) { IsExcluded = path => IsLeftOut(prefix.Length == 0 ? path : prefix + "/" + path, left) });
        }
    }

    public SnapshotSourceInfo Info { get; }

    /// <summary>Files that lie only in the cloud (OneDrive, iCloud): they are not fetched, and an older version of them is kept.</summary>
    public int InCloudCount => _inCloud.Count;

    public async IAsyncEnumerable<SourceEntry> ScanAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_drives is [{ Prefix: "" } only])
        {
            await foreach (var item in only.Source.ScanAsync(cancellationToken)) yield return item;
            yield break;
        }
        var present = _drives.Where(drive => Directory.Exists(drive.Root)).ToList();
        if (present.Count == 0) throw new SnapshotSourceException(T("Keiner der ausgewählten Ordner ist da.", "None of the chosen folders is there."));
        foreach (var drive in _drives)
        {
            var folder = new ManifestEntry { Folder = "", Name = drive.Prefix, Type = EntryType.Folder };
            // With an error its files are not gone: the last version of them is kept.
            yield return present.Contains(drive) ? new SourceEntry(folder) : new SourceEntry(folder, T("Das Laufwerk ist nicht angeschlossen", "The drive is not connected"));
        }
        foreach (var drive in present)
            await foreach (var item in drive.Source.ScanAsync(cancellationToken))
                yield return item with { Entry = item.Entry with { Folder = item.Entry.Folder.Length == 0 ? drive.Prefix : drive.Prefix + "/" + item.Entry.Folder } };
    }

    public async Task<ManifestEntry?> GetAsync(ManifestEntry entry, CancellationToken cancellationToken)
    {
        if (Find(entry) is not var (drive, inner)) return entry;
        return await drive.Source.GetAsync(inner, cancellationToken) is { } found ? found with { Folder = entry.Folder } : null;
    }

    public Task<Stream> OpenReadAsync(ManifestEntry entry, CancellationToken cancellationToken)
    {
        if (Find(entry) is not var (drive, inner)) throw new FileNotFoundException(entry.Path);
        if (ComputerPaths.ToLocal(entry.Path) is { } path && IsInCloud(path))
        {
            _inCloud.TryAdd(entry.Path, true);
            throw new IOException(T("Die Datei liegt nur in der Cloud", "The file is only in the cloud"));
        }
        return drive.Source.OpenReadAsync(inner, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var drive in _drives) await drive.Source.DisposeAsync();
    }

    private (Drive Drive, ManifestEntry Entry)? Find(ManifestEntry entry)
    {
        if (_drives is [{ Prefix: "" } only]) return (only, entry);
        return _drives.FirstOrDefault(drive => ComputerPaths.IsWithin(entry.Folder, drive.Prefix) && entry.Folder.Length > 0) is { } found
            ? (found, entry with { Folder = Cut(entry.Folder, found.Prefix) }) : null;
    }

    private static bool IsInCloud(string path) => OperatingSystem.IsWindows() ? (File.GetAttributes(path) & InCloud) != 0 : OperatingSystem.IsMacOS() && MacFile.IsInCloud(path);

    private static string Cut(string path, string prefix) => prefix.Length == 0 ? path : path.Length == prefix.Length ? "" : path[(prefix.Length + 1)..];

    private static bool IsLeftOut(string path, IReadOnlyList<string> excluded) =>
        Rubbish.Contains(path[(path.LastIndexOf('/') + 1)..]) || path.Contains("/~$", StringComparison.Ordinal) || excluded.Any(folder => ComputerPaths.IsWithin(path, folder));

    /// <summary>Without what lies in another chosen folder anyway.</summary>
    private static List<string> Reduce(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (var path in paths.Order(StringComparer.OrdinalIgnoreCase))
            if (!result.Any(folder => ComputerPaths.IsWithin(path, folder))) result.Add(path);
        return result;
    }
}
