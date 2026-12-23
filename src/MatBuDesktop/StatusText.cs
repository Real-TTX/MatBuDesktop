using MatBuDesktop.Core.Business;

namespace MatBuDesktop;

/// <summary>A state in words, the same in the window, in the title bar and next to the clock.</summary>
internal sealed record StatusText(string Title, string Detail, string Icon, string Color)
{
    public static StatusText Of(ComputerStatus status)
    {
        var last = status.LastBackup is { } time ? T("Letzte Sicherung: ", "Last backup: ") + Ui.When(time) + "." : T("Noch keine Sicherung.", "No backup yet.");
        return status.State switch
        {
            ComputerState.NotConnected => new(T("Nicht verbunden", "Not connected"), "", "plug", "text-muted"),
            ComputerState.NoFolders => new(T("Noch keine Ordner gewählt", "No folders chosen yet"), "", "folder", "text-muted"),
            ComputerState.Running => new(status.Percent is { } percent ? F("Sichert, {0} %", "Backing up, {0} %", percent) : T("Sichert …", "Backing up …"), Progress(status), "upload", "accent"),
            ComputerState.Waiting => new(T("Wartet auf die Verbindung", "Waiting for the connection"), T("Es geht von selbst weiter.", "It goes on by itself."), "plug", "warning"),
            ComputerState.Paused => new(T("Angehalten", "Paused"), T("Der nächste Lauf macht hier weiter. ", "The next run goes on from here. ") + last, "pause", "warning"),
            ComputerState.Failed => new(T("Nicht gesichert", "Not backed up"), status.Reason, "alert", "danger"),
            ComputerState.Disconnected => new(T("Dieser Computer wurde getrennt", "This computer was disconnected"), T("Verbinde ihn neu, um weiter zu sichern.", "Connect it again to go on backing up."), "x-circle", "danger"),
            ComputerState.NoRoom => new(T("Kein Platz mehr", "No room left"), T("Deine Sicherungen bleiben erhalten. Bitte deinen Admin um mehr Platz.", "Your backups stay. Ask your admin for more room."), "alert", "danger"),
            ComputerState.Overdue => new(T("Lange nicht gesichert", "Not backed up for a long time"), last, "alert", "warning"),
            _ => status.LastBackup is null ? new(T("Bereit", "Ready"), last, "check", "success") : new(T("Gesichert", "Backed up"), last, "check-circle", "success")
        };
    }

    private static string Progress(ComputerStatus status) => status.Progress?.Details is not { } details ? T("Verbindet sich …", "Connecting …")
        : details.TotalBytes == 0 ? F("{0} gefunden …", "{0} found …", Ui.Files(details.Files))
        : F("{0} von {1} verglichen, {2} neu übertragen.", "{0} of {1} compared, {2} newly sent.", Ui.Size(details.Bytes), Ui.Size(details.TotalBytes), Ui.Size(details.SentBytes));
}
