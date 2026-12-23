namespace MatBuDesktop.Core.Business;

/// <summary>How much a folder holds, for the choice of folders. What cannot be read does not count, links are not followed.</summary>
public static class FolderSize
{
    private static readonly EnumerationOptions Options = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    public static Task<long> MeasureAsync(string folder, CancellationToken cancellationToken) => Task.Run(() =>
    {
        var bytes = 0L;
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*", Options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try { bytes += file.Length; }
                catch (IOException) { }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        return bytes;
    }, cancellationToken);
}
