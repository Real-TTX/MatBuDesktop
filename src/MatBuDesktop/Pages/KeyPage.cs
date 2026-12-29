using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatBu.Services.Repository;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatBuDesktop.Core.Models;
using MatDesktop;

namespace MatBuDesktop.Pages;

/// <summary>The recovery key of a target. Of a new one the person first has to say that it is kept: before that neither the key nor the target is used.</summary>
internal sealed class KeyPage : Page
{
    private readonly BackupJob _job;
    private readonly RepositoryKey _key;
    private readonly CheckBox _kept = new();
    private readonly Button _next;

    public KeyPage(MainWindow window, BackupJob job, RepositoryKey key, bool isNew = false) : base(window, T("Wiederherstellungsschlüssel", "Recovery key"),
        T("Bewahre ihn getrennt vom Ziel auf. Ohne diesen Computer kommst du nur damit an deine Sicherungen.", "Keep it apart from the target. Without this computer it is the only way to your backups."))
    {
        (_job, _key) = (job, key);
        var text = new SelectableTextBlock { Text = Shown, FontFamily = MatTheme.MonoFont(), FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, LineSpacing = 6 }.Named(T("Wiederherstellungsschlüssel", "Recovery key"));
        text.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXl");
        var body = new StackPanel
        {
            Spacing = 18,
            Children =
            {
                Ui.Card(new StackPanel
                {
                    Spacing = 16,
                    Children = { text, new MatActionBar { Children = { Ui.Button("save", T("Als Datei speichern", "Save as a file"), () => _ = SaveAsync()), Ui.Button("copy", T("Kopieren", "Copy"), () => _ = CopyAsync()) } } }
                }, 22)
            }
        };
        _next = Ui.Button("chevron-right", T("Weiter", "Next"), Next, isPrimary: true);
        _next.IsEnabled = false;
        var bar = new MatActionBar();
        if (isNew)
        {
            _kept.Content = Ui.Choice(T("Ich habe den Schlüssel aufbewahrt", "I have kept the key"), T("Vorher schreibt MatBu nichts an dieses Ziel.", "Before that MatBu writes nothing to this target."));
            _kept.IsCheckedChanged += (_, _) => _next.IsEnabled = _kept.IsChecked == true;
            body.Children.Add(_kept);
            bar.Children.Add(_next);
        }
        bar.Children.Add(Ui.Button("back", T("Zurück", "Back"), () =>
        {
            if (isNew) window.Show(MainWindow.Place.Target, new TargetPage(window, job, isEncrypted: true));
            else window.Go(MainWindow.Place.Job, job);
        }));
        Frame.Body = MatPage.FormBody(body, 720);
        Frame.SetFooter(bar);
    }

    /// <summary>In two lines, so that nobody has to look for the place while copying it by hand.</summary>
    private string Shown => _key.ToRecoveryText() is var text ? text[..34] + "\n" + text[35..] : "";
    private string TargetName => _job.Name.Length > 0 ? _job.Name : Backups.NameOf(_job.Target);
    internal string KeyText => _key.ToRecoveryText();
    internal bool CanGoOn => _next.IsEnabled;
    internal bool IsKept { set => _kept.IsChecked = value; }

    internal void Next() => _ = TryAsync(() =>
    {
        if (!CanGoOn) return Task.CompletedTask;
        Window.Core.Keys.Save(_key);
        Window.Go(MainWindow.Place.Job, _job with { KeyId = _key.Id });
        return Task.CompletedTask;
    });

    private Task CopyAsync() => TryAsync(async () =>
    {
        if (Window.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(_key.ToRecoveryText());
        Frame.Message.Show(T("Der Schlüssel ist kopiert.", "The key is copied."), MatInfoSeverity.Success);
    });

    private Task SaveAsync() => TryAsync(async () =>
    {
        var name = string.Concat($"{T("MatBu-Schlüssel", "MatBu key")} {TargetName}".Select(letter => Path.GetInvalidFileNameChars().Contains(letter) || letter is ':' or '\\' or '/' ? '-' : letter));
        var picked = await Window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title = T("Wo den Schlüssel aufbewahren?", "Where to keep the key?"), SuggestedFileName = name + ".txt", DefaultExtension = "txt", FileTypeChoices = [FilePickerFileTypes.TextPlain] });
        if (picked?.TryGetLocalPath() is { } file) await WriteAsync(file);
    });

    internal Task WriteAsync(string file) => TryAsync(async () =>
    {
        await Task.Run(() => KeyStore.WriteFile(_key, TargetName, _job.Target, file, mayReplace: true));
        Frame.Message.Show(F("Gespeichert: {0}", "Saved: {0}", file), MatInfoSeverity.Success);
    });
}
