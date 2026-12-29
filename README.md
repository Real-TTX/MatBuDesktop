# MatBu (Desktop)

MatBu für Windows, macOS und Linux: sichert Ordner des eigenen Computers auf ein [MatBu](https://github.com/Real-TTX/MatBu), ohne Freigabe auf dem Rechner. Oder ganz ohne Server auf eine USB-Platte, ein NAS oder einen anderen Ordner.

Unter **Ziele** stehen Ordner, Laufwerke, Netzwerkfreigaben und der MatBu-Server, jedes mit eigenen Ordnern und eigenem Zeitplan; ihr Zustand steht auch unten im Menü. MatBu läuft im Infobereich und aktualisiert sich selbst, nie während einer Sicherung.

## Laden

[Neueste Version](https://github.com/Real-TTX/MatBuDesktop/releases/tag/release-channel): unter Windows `MatBuSetup.exe`, auf dem Mac `MatBu-macOS-arm64.dmg` (Apple Silicon) oder `MatBu-macOS-x64.dmg` (Intel). Die Mac-App ist noch nicht bei Apple beglaubigt; beim ersten Mal unter Systemeinstellungen › Datenschutz & Sicherheit „Dennoch öffnen“ wählen.

Als Ziel braucht ein MatBu die Version 0.7.48 oder neuer; dort schaltet ein Admin unter **Computer → Vorgabe für neue Personen** das Sichern ein.

Noch nicht dabei: Dateien, die gerade ein anderes Programm geöffnet hält. MatBu sichert sie, sobald sie wieder frei sind.

![Übersicht mit zwei Sicherungen](docs/images/overview-light.png)

![Ziele: Laufwerk, Netzwerkfreigabe oder MatBu-Server](docs/images/targets-light.png)

- **Linux** (x64): `MatBu-linux-x64.tar.gz` entpacken und `./install.sh` starten – ohne Root-Rechte; `./install.sh --remove` entfernt es wieder.

## Aufbau

| Ordner | Inhalt |
| --- | --- |
| `server/` | MatBu als Submodul. Benutzt wird nur `server/MatBu.Repository`: derselbe Code zerlegt auf dem Server und hier Dateien in Blöcke und verwaltet den Speicher am Ziel. |
| `src/MatBuDesktop.Core` | Modelle, Geschäftslogik, Weg zum Server; keine Oberfläche |
| `src/MatBuDesktop` | Fenster und Infobereich (Avalonia, `MatDesktop/` ist eine Kopie und wird dort nicht geändert) |
| `src/MatBuDesktop.Cli` | `matbu` für die Kommandozeile |

## Bauen und ausprobieren

```powershell
git clone --recurse-submodules https://github.com/Real-TTX/MatBuDesktop.git
dotnet run --project src/MatBuDesktop
dotnet test tests/MatBuDesktop.Tests
```

Die Tests gehen einmal durch das ganze Fenster, gegen das echte MatBu aus `server/`. Mit `MATBU_SHOTS=<Ordner>` legen sie Bilder aller Seiten ab; `scripts/shots.ps1` macht die in `docs/images` neu, ohne Namen und Pfade des Rechners. Echte Ordner des Rechners bekommen sie nie zu sehen (`JobPage.Known`).

Pakete:

```powershell
dotnet publish src/MatBuDesktop -c Release -r win-x64 -o publish
```

`publish/MatBuDesktop.exe` ist das Setup (`--quiet --start`, `--update`, `--uninstall --quiet` ohne Fragen). Auf dem Mac mit `-r osx-arm64` und danach `scripts/package-macos.sh`.

### Release

`.github/workflows/build.yml` baut, prüft und packt bei jedem Push. **Veröffentlicht wird nur von `main`**: Ein Push dorthin erneuert `release-channel` (dort sehen MatBu und MatLauncher nach) und legt `v<Version>` an. Auf jedem anderen Branch bleiben die Pakete am Lauf der Actions hängen (`packages-windows`, `packages-macos`).

MatBu sieht alle sechs Stunden nach, prüft die Prüfsumme und tauscht sich aus, wenn kein Fenster offen ist und keine Sicherung läuft. Hat MatLauncher es installiert, kommen die Updates von dort.

Ohne Fenster geht es mit `src/MatBuDesktop.Cli`:

`matbu connect <Adresse>` zeigt eine Adresse und einen Code; dort im Browser anmelden und bestätigen. Dann `matbu add matbu <Ordner> …`, ohne Server `matbu add <Ziel> <Ordner> …` (verschlüsselt mit `matbu add --encrypt …`), danach `matbu backup`, `matbu versions`, `matbu restore 1 <Version> <Zielordner>`; `matbu status` zählt die Sicherungen auf. `matbu key 1 <Datei>` speichert den Schlüssel eines verschlüsselten Ziels, `matbu unlock 1 <Datei>` nimmt ihn auf einem anderen Computer an; ohne Datei zeigt oder fragt MatBu ihn, nie steht er in der Befehlszeile. Mit `MATBU_DATA_DIR` benutzt MatBu einen eigenen Datenordner.

## Ohne Server

- Am Ziel entsteht `MatBu/<Computer>`, im selben Format wie bei einem MatBu ([REPOSITORY-FORMAT](https://github.com/Real-TTX/MatBu)). Jeder Computer hat seinen eigenen Ordner, nie schreiben zwei in denselben; Sicherungen eines anderen Computers lassen sich lesen.
- Der Index liegt auf dem Computer, nicht am Ziel. Fehlt er, wird er aus dem Ziel neu gelesen.
- Ist das Ziel nicht da, wartet MatBu. Liegt dort etwas anderes als bisher, schreibt es nichts und fragt.
- Höchstens einmal am Tag räumt MatBu nach einer Sicherung auf: alte Stände gehen (die letzten drei nie, und keiner, solange plötzlich viele Dateien fehlen), ein Teil des Ziels wird gelesen und verglichen.
- Ein NAS wird über den Pfad des Systems benutzt (`\\nas\ordner`, `/Volumes/…`), mit der Anmeldung des Systems; MatBu merkt sich kein Kennwort.
- **Verschlüsselt, wenn du willst:** Beim Anlegen „Sicherungen verschlüsseln“ ankreuzen. MatBu zeigt einen Wiederherstellungsschlüssel und schreibt erst, wenn du bestätigst, dass du ihn aufbewahrt hast. Am Ziel sind dann weder Inhalte noch Namen von Dateien lesbar (AES-256-GCM), nur der Name des Computers, Größen und Zeiten bleiben sichtbar.
- Der Schlüssel gehört zum Ziel: Alle Sicherungen dieses Computers dort benutzen denselben, und nachträglich lässt sich daran nichts ändern. MatBu vergisst ihn nicht, auch wenn das Ziel entfernt wird; zu sehen ist er unter **Ziele → Bearbeiten → Allgemein**.
- Auf einem neuen Computer fragt MatBu nach dem Schlüssel, beim Wiederherstellen und beim Anlegen des Ziels. Ohne ihn liest niemand die Sicherungen, auch MatBu nicht.
- **Weniger Schutz als mit einem Server:** Wer den Computer in der Hand hat, auch ein Erpressungstrojaner, kann die Sicherungen auf dem Laufwerk löschen. Ein MatBu lässt das nicht zu.

## Was gilt

- Ein Lauf behält seine Nummer, bis die ganze Version am Ziel ist. Bricht die Verbindung ab oder startet einer der beiden Rechner neu, geht er dort weiter, wo er war.
- In einer Version ist unter Windows das Laufwerk der oberste Ordner: `C:\Users\Anna` heißt dort `C/Users/Anna`. Fehlt ein Laufwerk, bleibt sein letzter Stand erhalten.
- Dateien, die nur in der Cloud liegen (OneDrive, iCloud), lädt MatBu nicht herunter. Gab es schon einen Stand von ihnen, bleibt er.
- Wiederhergestellt wird in einen eigenen Ordner, nie über die Originale.
- Das Token des Computers und die Schlüssel verschlüsselter Ziele liegen unter Windows verschlüsselt (DPAPI) im Datenordner, auf dem Mac im Schlüsselbund, unter Linux im Schlüsselbund des Desktops (gibt es keinen, in einer Datei, die nur du lesen kannst). Mit `MATBU_DATA_DIR` liegen sie auf Mac und Linux als solche Dateien im Datenordner.
- Ein verschlüsseltes Ziel auf einem verbundenen MatBu richtet der Admin dort ein; hier ist dafür nichts zu tun.
