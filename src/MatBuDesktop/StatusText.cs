using MatBuDesktop.Core.Business;
using MatDesktop;

namespace MatBuDesktop;

/// <summary>A state in words, the same in the window, in the title bar and next to the clock.</summary>
internal sealed record StatusText(string Title, string Detail, string Icon, string Color)
{
    /// <summary>The colour of a dot or an icon.</summary>
    public string Key => MatTheme.KeyOf("--mat-" + Color);
    public MatTone Tone => Color switch { "success" => MatTone.Success, "warning" => MatTone.Warning, "danger" => MatTone.Danger, "accent" => MatTone.Accent, _ => MatTone.Muted };

    public static StatusText Of(JobStatus? status)
    {
        if (status is null) return new(T("Noch nichts eingerichtet", "Nothing set up yet"), "", "folder", "text-muted");
        var last = status.LastBackup is { } time ? T("Letzte Sicherung: ", "Last backup: ") + Ui.When(time) + "." : T("Noch keine Sicherung.", "No backup yet.");
        var isLocal = status.Job.IsLocal;
        return status.State switch
        {
            JobState.Running => new(status.Percent is { } percent ? F("Sichert, {0} %", "Backing up, {0} %", percent) : T("Sichert …", "Backing up …"), Progress(status), "upload", "accent"),
            JobState.Waiting => new(isLocal ? T("Wartet auf das Ziel", "Waiting for the target") : T("Wartet auf die Verbindung", "Waiting for the connection"), isLocal ? status.Reason : T("Es geht von selbst weiter.", "It goes on by itself."), "plug", "warning"),
            JobState.Missing => new(T("Laufwerk ist nicht da", "The drive is not there"), F("Es geht weiter, sobald „{0}“ wieder da ist. ", "It goes on as soon as “{0}” is back. ", status.Job.Target) + last, "plug", "warning"),
            JobState.Paused => new(T("Angehalten", "Paused"), T("Der nächste Lauf macht hier weiter. ", "The next run goes on from here. ") + last, "pause", "warning"),
            JobState.Failed => new(T("Nicht gesichert", "Not backed up"), status.Reason, "alert", "danger"),
            JobState.Damaged => new(T("Die Sicherung ist beschädigt", "The backup is damaged"), T("Prüfe das Laufwerk. Beim nächsten Lauf wird neu gesichert, was fehlt.", "Check the drive. The next run backs up again what is missing."), "alert", "danger"),
            JobState.Held => new(T("Viele Dateien sind verschwunden", "Many files have disappeared"), T("Alte Stände bleiben, bis du sagst, dass das stimmt.", "Old versions stay until you say that this is right."), "alert", "warning"),
            JobState.Disconnected => new(T("Nicht verbunden", "Not connected"), T("Verbinde diesen Computer neu, um weiter zu sichern.", "Connect this computer again to go on backing up."), "x-circle", "danger"),
            JobState.Locked when status.IsKeyringLocked => new(T("Schlüsselbund gesperrt", "Keyring locked"), T("Starte MatBu neu und gib sein Kennwort ein, um weiter zu sichern.", "Restart MatBu and enter its password to go on backing up."), "key", "danger"),
            JobState.Locked => new(T("Der Schlüssel fehlt", "The key is missing"), T("Gib den Wiederherstellungsschlüssel ein, um weiter zu sichern.", "Enter the recovery key to go on backing up."), "key", "danger"),
            JobState.NoRoom => new(T("Kein Platz mehr", "No room left"), T("Deine Sicherungen bleiben erhalten. Bitte deinen Admin um mehr Platz.", "Your backups stay. Ask your admin for more room."), "alert", "danger"),
            JobState.Overdue => new(T("Lange nicht gesichert", "Not backed up for a long time"), last, "alert", "warning"),
            _ => status.LastBackup is null ? new(T("Bereit", "Ready"), last, "check", "success") : new(T("Gesichert", "Backed up"), last, "check-circle", "success")
        };
    }

    private static string Progress(JobStatus status) => status.Progress?.Details is not { } details ? status.Job.IsLocal ? T("Öffnet das Ziel …", "Opening the target …") : T("Verbindet sich …", "Connecting …")
        : details.TotalBytes == 0 ? F("{0} gefunden …", "{0} found …", Ui.Files(details.Files))
        : F("{0} von {1} verglichen, {2} neu übertragen.", "{0} of {1} compared, {2} newly sent.", Ui.Size(details.Bytes), Ui.Size(details.TotalBytes), Ui.Size(details.SentBytes));
}
