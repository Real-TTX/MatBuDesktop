using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using MatBuDesktop.Controls;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Server;

namespace MatBuDesktop.Pages;

/// <summary>One page of the window: a title, a place for messages, the content.</summary>
internal abstract class Page : UserControl
{
    private readonly CancellationTokenSource _left = new();
    /// <summary>The page starts next to the menu, also in a wide window.</summary>
    private readonly ColumnDefinition _column = new(1, GridUnitType.Star) { MaxWidth = 956 };
    private readonly TextBlock _title = Ui.Text("", "MatText.PageTitle"), _intro = Ui.Text("", "MatText.Muted");

    protected Page(MainWindow window, string title, string intro = "")
    {
        Window = window;
        SetTitle(title, intro);
        Message.Hide();
        Body = new StackPanel { Spacing = 16, Margin = new Thickness(28, 22, 28, 24), Children = { new StackPanel { Spacing = 4, Children = { _title, _intro } }, Message } };
        Content = new Grid { ColumnDefinitions = { _column }, Children = { Body } };
    }

    protected MainWindow Window { get; }
    protected StackPanel Body { get; }
    protected double MaxPageWidth { set => _column.MaxWidth = value; }
    protected InfoBar Message { get; } = new();
    /// <summary>Ends with the page.</summary>
    protected CancellationToken Left => _left.Token;

    protected void SetTitle(string title, string intro)
    {
        _title.Text = title;
        _intro.Text = intro;
        _intro.IsVisible = intro.Length > 0;
    }

    /// <summary>Whenever something about the backup is different, so up to twice a second.</summary>
    public virtual void Refresh() { }

    public virtual void Leave() => _left.Cancel();

    protected Task PickFolderAsync(string title, Action<string> then) => TryAsync(async () =>
    {
        var picked = await Window.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is { } folder) then(folder);
    });

    /// <summary>Runs what a button does; what goes wrong is said on the page.</summary>
    protected async Task TryAsync(Func<Task> work)
    {
        Message.Hide();
        try { await work(); }
        catch (OperationCanceledException) { }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException) { Message.Show(T("MatBu ist gerade nicht erreichbar.", "MatBu cannot be reached right now."), InfoSeverity.Error); }
        catch (Exception exception) when (exception is MatBuException or MatBu.Services.Repository.RepositoryException or IOException or UnauthorizedAccessException or ArgumentException or NotConnectedException)
        {
            Message.Show(exception.Message, InfoSeverity.Error);
        }
    }
}
