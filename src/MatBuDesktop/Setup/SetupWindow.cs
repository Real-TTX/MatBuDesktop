using System.Runtime.Versioning;
using MatBuDesktop.Core.Business;
using MatBuDesktop.Core.Infrastructure;
using MatDesktop;

namespace MatBuDesktop.Setup;

/// <summary>Install, update and remove in MatDesktop's setup window. The downloaded program is its own setup.</summary>
[SupportedOSPlatform("windows")]
internal static class SetupWindow
{
    public static MatSetupWindow Create(MatSetupMode mode, string folder, string? installed, Func<MatSetupRun, Task> work)
    {
        IReadOnlyList<MatSetupStep> steps = mode switch
        {
            MatSetupMode.Uninstall => [MatSetupStep.Uninstall(T("MatBu wird von diesem Computer entfernt. Deine Sicherungen bleiben erhalten.", "MatBu is removed from this computer. Your backups stay."))],
            MatSetupMode.Update => [MatSetupStep.Welcome(T("Ein laufendes MatBu wird beendet und danach wieder gestartet.", "A running MatBu is closed and started again afterwards."))],
            _ =>
            [
                MatSetupStep.Welcome(T("MatBu sichert Ordner dieses Computers auf ein Laufwerk, ein NAS oder einen MatBu-Server.", "MatBu backs up folders of this computer to a drive, a NAS or a MatBu server."), Ui.Text(F("Für dein Benutzerkonto, ohne Administratorrechte, nach\n{0}", "For your user account, without administrator rights, to\n{0}", folder), "MatText.Muted")),
                MatSetupStep.WithOptions(null,
                    MatSetupOption.Autostart(T("Im Infobereich, ohne Fenster. Nur so wird regelmäßig gesichert.", "Next to the clock, without a window. Only then it backs up regularly.")) with { IsOn = true },
                    MatSetupOption.DesktopShortcut(T("Im Startmenü steht MatBu immer.", "MatBu is always in the Start menu.")) with { IsOn = true })
            ]
        };
        return new MatSetupWindow(new MatSetup(App.ProductName, App.Version, App.Channel, mode, steps, work)
        {
            Logo = Ui.Logo, WordMark = Ui.WordMark(), InstalledVersion = installed,
            Finish = mode == MatSetupMode.Uninstall ? MatSetupStep.Finish(T("MatBu wurde entfernt.", "MatBu was removed."), offersStart: false) : MatSetupStep.Finish(T("MatBu ist installiert. Als Nächstes wählst du, wohin gesichert wird.", "MatBu is installed. Next you choose where the backup goes.")),
            DeleteDataText = T("Auch die Verbindungen und die Einstellungen löschen", "Also delete the connections and the settings"),
            DeleteDataDescription = T("Deine Sicherungen bleiben erhalten. Verschlüsselte öffnet dann nur noch der Wiederherstellungsschlüssel.", "Your backups stay. Encrypted ones then open only with the recovery key.")
        });
    }

    public static void Show(Installation installation, AppPaths paths, bool isUninstall, Action done)
    {
        var installed = installation.InstalledVersion;
        MatSetupWindow window = null!;
        window = Create(isUninstall ? MatSetupMode.Uninstall : installed is null ? MatSetupMode.Setup : MatSetupMode.Update, installation.ProgramFolder, installed, run => Task.Run(() =>
        {
            void Report(string step) => run.Progress.Report(new MatSetupReport(step, MatSetupStepState.Done));
            if (isUninstall) installation.Remove(run.DeleteData ? new MatBuApp(paths, App.Version) : null, Report);
            else installation.Install(Environment.ProcessPath!, installed is null ? new InstallChoices(run.Options.GetValueOrDefault("shortcut"), run.Options.GetValueOrDefault("autostart")) : new InstallChoices(), Report);
        }));
        var isDone = false;
        void End()
        {
            if (isDone) return;
            isDone = true;
            if (window.StartNow) installation.StartInstalled();
            done();
        }
        window.Finished += (_, _) => End();
        window.Closed += (_, _) => End();
        window.Show();
        window.Activate();
    }
}
