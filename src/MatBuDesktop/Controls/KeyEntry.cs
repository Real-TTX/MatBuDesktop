using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MatBuDesktop.Core.Infrastructure;
using MatDesktop;

namespace MatBuDesktop.Controls;

/// <summary>The field for a recovery key: typed, pasted or from the file that was saved.</summary>
internal sealed class KeyEntry : UserControl
{
    /// <summary>A saved key is a few lines; anything larger is another file.</summary>
    private const int LargestFile = 16 * 1024;
    // More than one line: of what is pasted into a field with one line only the first would arrive.
    private readonly TextBox _text = new() { AcceptsReturn = true, TextWrapping = Avalonia.Media.TextWrapping.Wrap, MinHeight = 62, FontFamily = MatTheme.MonoFont() };
    private readonly MatFormField _field = new() { Label = T("Wiederherstellungsschlüssel", "Recovery key"), Hint = T("56 Zeichen. Groß oder klein ist egal.", "56 characters. Upper or lower case does not matter.") };

    /// <param name="submit">What Enter does.</param>
    public KeyEntry(Action submit)
    {
        _text.AddHandler(KeyDownEvent, (_, pressed) =>
        {
            if (pressed.Key != Key.Enter) return;
            pressed.Handled = true;
            submit();
        }, RoutingStrategies.Tunnel);
        var pick = Ui.Button("folder-open", T("Aus Datei", "From a file"), () => _ = PickAsync());
        (pick.Margin, pick.VerticalAlignment) = (new Thickness(8, 0, 0, 0), Avalonia.Layout.VerticalAlignment.Top);
        _field.Content = new DockPanel { Children = { pick.Docked(Dock.Right), _text.Named(_field.Label) } };
        Content = _field;
    }

    internal string Text { get => _text.Text ?? ""; set => _text.Text = value; }
    internal string? Problem => _field.Error;

    /// <summary>What is wrong with the key stands at the field; everything else is for the page.</summary>
    public async Task<bool> UseAsync(Func<string, Task> unlock)
    {
        _field.Error = null;
        try
        {
            await unlock(Text);
            return true;
        }
        catch (ArgumentException exception)
        {
            _field.Error = exception.Message;
            _text.Focus();
            return false;
        }
    }

    private async Task PickAsync()
    {
        if (TopLevel.GetTopLevel(this) is not { } window) return;
        var picked = await window.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions { Title = T("Datei mit dem Schlüssel", "File with the key"), FileTypeFilter = [FilePickerFileTypes.TextPlain, FilePickerFileTypes.All] });
        if (picked.FirstOrDefault()?.TryGetLocalPath() is not { } file) return;
        await UseAsync(async _ =>
        {
            try { Text = KeyStore.Parse(new FileInfo(file).Length <= LargestFile ? await File.ReadAllTextAsync(file) : "-").ToRecoveryText(); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { throw new ArgumentException(exception.Message); }
        });
    }
}
