using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using MatBuDesktop.Core.Models;
using MatDesktop;

namespace MatBuDesktop.Dialogs;

/// <summary>One question with two answers. Enter and Escape both leave everything as it is when the question is about losing something.</summary>
internal sealed class ConfirmDialog : MatWindow
{
    private ConfirmDialog(string title, string message, string confirm, bool isDestructive)
    {
        (Title, Width, SizeToContent, CanResize, ShowInTaskbar) = (title, 440, SizeToContent.Height, false, false);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var yes = new Button { Content = confirm, IsDefault = !isDestructive, Theme = Ui.Theme(isDestructive ? "MatButton.Danger" : "MatButton.Primary") };
        var no = new Button { Content = T("Abbrechen", "Cancel"), IsCancel = true, IsDefault = isDestructive };
        yes.Click += (_, _) => Close(true);
        no.Click += (_, _) => Close(false);
        Content = new StackPanel
        {
            Margin = new Thickness(24, 22), Spacing = 12,
            Children = { Ui.Text(title, "MatText.SectionTitle"), Ui.Text(message), new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0), Children = { no, yes } } }
        };
    }

    public static Task<bool> AskToRemoveAsync(Window owner, BackupJob job) => AskAsync(owner, F("„{0}“ entfernen?", "Remove “{0}”?", job.Name),
        T("Dorthin wird nicht mehr gesichert. Die vorhandenen Sicherungen bleiben.", "Nothing is backed up there any more. The backups so far stay."), T("Entfernen", "Remove"), isDestructive: true);

    public static async Task<bool> AskAsync(Window owner, string title, string message, string confirm, bool isDestructive = false) =>
        await new ConfirmDialog(title, message, confirm, isDestructive).ShowDialog<bool?>(owner) == true;
}
