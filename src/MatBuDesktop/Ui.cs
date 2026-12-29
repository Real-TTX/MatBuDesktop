using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using MatBuDesktop.Core.Models;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>What every page needs: pictures, texts for times and sizes, the few building blocks. The look is MatDesktop's.</summary>
internal static class Ui
{
    private static readonly Lazy<WindowIcon> Icon = new(() => new WindowIcon(Open("matbu.ico")));
    private static readonly Lazy<Bitmap> Mark = new(() => new Bitmap(Open("logo-256.png")));

    public static WindowIcon AppIcon => Icon.Value;
    public static Bitmap Logo => Mark.Value;
    public static Stream Open(string asset) => AssetLoader.Open(new Uri("avares://MatBuDesktop/Assets/" + asset));
    public static void Post(Action action) => Dispatcher.UIThread.Post(action);

    public static ControlTheme Theme(string key) => Application.Current!.TryGetResource(key, null, out var value) && value is ControlTheme theme
        ? theme : throw new InvalidOperationException($"The control theme {key} is missing.");

    /// <summary>A page of the browser or a folder.</summary>
    public static void OpenExternal(string target)
    {
        try { Process.Start(new ProcessStartInfo(target) { UseShellExecute = true })?.Dispose(); }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { }
    }

    public static string When(DateTimeOffset value)
    {
        var local = value.LocalDateTime;
        var time = local.ToString("t", Culture);
        return (DateTime.Today - local.Date).Days switch
        {
            0 => T("Heute, ", "Today, ") + time,
            1 => T("Gestern, ", "Yesterday, ") + time,
            -1 => T("Morgen, ", "Tomorrow, ") + time,
            _ => local.ToString("d", Culture) + ", " + time
        };
    }

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var (value, unit) = ((double)bytes, 0);
        while (value >= 1000 && unit < units.Length - 1) (value, unit) = (value / 1024, unit + 1);
        return value.ToString(unit < 2 || value >= 100 ? "N0" : "N1", Culture) + " " + units[unit];
    }

    public static string Files(long count) => count == 1 ? T("1 Datei", "1 file") : F("{0:N0} Dateien", "{0:N0} files", count);

    public static TextBlock Text(string text, string? theme = null, bool wraps = true)
    {
        var block = new TextBlock { Text = text, TextWrapping = wraps ? TextWrapping.Wrap : TextWrapping.NoWrap, TextTrimming = wraps ? TextTrimming.None : TextTrimming.CharacterEllipsis };
        return theme is null ? block : block.Themed(theme);
    }

    public static Button Button(string icon, string text, Action click, bool isPrimary = false)
    {
        var button = new Button { Content = new MatIconLabel { Icon = icon, Text = text }, VerticalAlignment = VerticalAlignment.Center };
        if (isPrimary) button.Theme = Theme("MatButton.Primary");
        AutomationProperties.SetName(button, text);
        button.Click += (_, _) => click();
        return button;
    }

    public static Button Danger(string icon, string text, Action click) => Button(icon, text, click).Themed("MatButton.Danger");

    public static MenuItem MenuItem(string icon, string text, Action click)
    {
        var item = new MenuItem { Header = text, Icon = new MatIcon { Icon = icon, Size = 16 } };
        item.Click += (_, _) => click();
        return item;
    }

    public static T Named<T>(this T control, string name) where T : Control
    {
        AutomationProperties.SetName(control, name);
        return control;
    }

    public static string IconOf(TargetKind kind) => kind switch { TargetKind.Server => "server", TargetKind.Share => "network", _ => "hard-drive" };
    public static string NameOf(TargetKind kind) => kind switch { TargetKind.Server => T("MatBu-Server", "MatBu server"), TargetKind.Share => T("Netzwerkfreigabe", "Network share"), _ => T("Ordner oder Laufwerk", "Folder or drive") };

    /// <summary>The kind of a target, and that it is encrypted.</summary>
    public static string KindOf(BackupJob job) => NameOf(job.Kind) + (job.IsEncrypted ? T(" · verschlüsselt", " · encrypted") : "");

    /// <summary>Beside a box to tick: what it is, and under it what follows from it.</summary>
    public static StackPanel Choice(string title, string detail) => new() { Spacing = 2, Margin = new Thickness(4, 0, 0, 0), Children = { Text(title), Text(detail, "MatText.Muted") } };

    public static Border Card(Control content, double padding = 18) => new Border { Child = content, Padding = new Thickness(padding) }.Themed("MatCard");

    /// <summary>"Mat" and, in the colour of the app, "Bu".</summary>
    public static TextBlock WordMark()
    {
        var mark = new TextBlock { VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeight.SemiBold }.Use(TextBlock.FontSizeProperty, "Mat.FontSizeXl");
        var second = new Run("Bu");
        second.Bind(TextElement.ForegroundProperty, mark.GetResourceObservable("Mat.AccentText"));
        mark.Inlines = [new Run("Mat"), second];
        return mark;
    }

    /// <summary>A line of a list: icon, two lines of text, something at the end.</summary>
    public static Grid Row(Control lead, string title, string detail, Control? end = null, bool wraps = false)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { Text(title, wraps: false) } };
        if (detail.Length > 0) text.Children.Add(Text(detail, "MatText.Muted", wraps));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(0, 9), Children = { lead, text } };
        // Margins, not ColumnSpacing: with it a long text makes the grid wider than its place.
        text.Margin = new Thickness(14, 0);
        lead.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        if (end is null) return row;
        end.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(end, 2);
        row.Children.Add(end);
        return row;
    }

    public static MatIcon Glyph(string icon, string color = "Mat.TextMuted", double size = 20) => new MatIcon { Icon = icon, Size = size, VerticalAlignment = VerticalAlignment.Center }.Use(MatIcon.ForegroundProperty, color);
}
