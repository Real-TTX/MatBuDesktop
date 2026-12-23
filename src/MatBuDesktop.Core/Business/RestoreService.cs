using MatBu.Services.Repository;

namespace MatBuDesktop.Core.Business;

/// <summary>Brings files of a version back into a folder. Never over the originals: they come into a folder of their own.</summary>
public sealed class RestoreService(MatBuApp app)
{
    /// <param name="paths">What to bring back, as paths of the version ("C/Users/Anna/Documents"); empty = everything.</param>
    public async Task<RestoreReport> RunAsync(long version, IReadOnlyList<string> paths, string folder, IProgress<RestoreProgress>? progress, CancellationToken cancellationToken)
    {
        var client = app.Client();
        var (sessionId, versionId) = await client.OpenVersionAsync(version, cancellationToken);
        await using var opened = await client.OpenSessionAsync(sessionId, TimeSpan.FromMinutes(30), cancellationToken);
        // Large files keep the disk busy for longer than MatBu waits for the next word.
        await using var session = new WatchedSession(opened, TimeSpan.FromMinutes(5));
        var snapshot = await session.GetSnapshotAsync(versionId, cancellationToken) ?? throw new RepositoryException(T("Diese Version gibt es nicht mehr.", "This version no longer exists."));
        Directory.CreateDirectory(folder);
        await using var target = new LocalRestoreTarget(folder);
        return await new VersionRestorer(app.LogFor<VersionRestorer>()).RunAsync(snapshot, new RepositoryReader(session), paths, target, progress, cancellationToken);
    }
}
