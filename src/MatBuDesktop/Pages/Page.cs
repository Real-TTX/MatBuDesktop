using Avalonia.Controls;
using Avalonia.Platform.Storage;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Server;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>One page of the window in the frame every program of the family has: title, messages, content, buttons below.</summary>
internal abstract class Page : UserControl
{
    private readonly CancellationTokenSource _left = new();

    protected Page(MainWindow window, string title, string? intro = null)
    {
        (Window, Frame) = (window, new MatPage(title, intro));
        Content = Frame;
    }

    protected MainWindow Window { get; }
    protected MatPage Frame { get; }
    /// <summary>Ends with the page.</summary>
    protected CancellationToken Left => _left.Token;

    /// <summary>Whenever something about the backup is different, so up to twice a second.</summary>
    public virtual void Refresh() { }

    public virtual void Leave() => _left.Cancel();

    protected Task PickFolderAsync(string title, Action<string> then) => TryAsync(async () =>
    {
        var picked = await Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } folder) then(folder);
    });

    protected Task OpenBackupAsync() => PickFolderAsync(T("Wo liegt die Sicherung?", "Where is the backup?"), Window.RestoreFrom);

    /// <summary>Runs what a button does; what goes wrong is said on the page.</summary>
    protected async Task TryAsync(Func<Task> work)
    {
        Frame.Message.Hide();
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException) { Frame.Message.Show(T("MatBu ist gerade nicht erreichbar.", "MatBu cannot be reached right now."), MatInfoSeverity.Error); }
        catch (Exception exception) when (exception is MatBuException or MatBu.Services.Repository.RepositoryException or IOException or UnauthorizedAccessException or ArgumentException or NotConnectedException)
        {
            Frame.Message.Show(exception.Message, MatInfoSeverity.Error);
        }
    }
}
