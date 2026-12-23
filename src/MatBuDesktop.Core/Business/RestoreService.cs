using MatBu.Services.Repository;
using MatBuDesktop.Core.Models;

namespace MatBuDesktop.Core.Business;

/// <summary>Brings files of a version back into a folder. Never over the originals: they come into a folder of their own.</summary>
public sealed class RestoreService(MatBuApp app, BackupJob job)
{
    /// <summary>What a version holds in a folder; "" = the drives or the top of the disk. Folders first.</summary>
    public async Task<IReadOnlyList<BackupItem>> ListAsync(string version, string folder, CancellationToken cancellationToken)
    {
        await using var opened = await app.PlaceOf(job).OpenVersionAsync(version, TimeSpan.FromSeconds(20), cancellationToken);
        var session = opened.Session!;
        var snapshot = await session.GetSnapshotAsync(opened.Group, cancellationToken) ?? throw new RepositoryException(T("Diese Version gibt es nicht mehr.", "This version no longer exists."));
        return [.. (await new RepositoryReader(session).ListFolderAsync(snapshot.Manifest, folder, cancellationToken))
            .Select(item => new BackupItem(item.Path, item.Name, item.Type == EntryType.Folder, item.Size, FileTimes.ToUtc(item.Modified)))
            .OrderBy(item => !item.IsFolder).ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    /// <param name="paths">What to bring back, as paths of the version ("C/Users/Anna/Documents"); empty = everything.</param>
    public async Task<RestoreReport> RunAsync(string version, IReadOnlyList<string> paths, string folder, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        await using var opened = await app.PlaceOf(job).OpenVersionAsync(version, TimeSpan.FromMinutes(30), cancellationToken);
        // Large files keep the disk busy for longer than MatBu waits for the next word.
        await using var session = new WatchedSession(opened.Session!, TimeSpan.FromMinutes(5));
        var snapshot = await session.GetSnapshotAsync(opened.Group, cancellationToken) ?? throw new RepositoryException(T("Diese Version gibt es nicht mehr.", "This version no longer exists."));
        Directory.CreateDirectory(folder);
        await using var target = new LocalRestoreTarget(folder);
        var report = await new VersionRestorer(app.LogFor<VersionRestorer>()).RunAsync(snapshot, new RepositoryReader(session), paths, target, progress, cancellationToken);
        // Perhaps the target is damaged. A MatBu finds out by itself; here the next run looks at everything.
        if (report.ErrorCount > 0 && job.IsLocal && app.FindJob(job.Id) is not null) app.StateOf(job.Id).Update(state => state with { IsDoubtful = true });
        return report;
    }
}

/// <summary>A file or folder of a version.</summary>
public sealed record BackupItem(string Path, string Name, bool IsFolder, long Size, DateTime Modified);
