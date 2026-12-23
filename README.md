# MatBu (Desktop)

MatBu für Windows und macOS: sichert Ordner des eigenen Computers auf ein [MatBu](https://github.com/Real-TTX/MatBu), ohne Freigabe auf dem Rechner. Oder ganz ohne Server auf eine USB-Platte, ein NAS oder einen anderen Ordner.

**Stand:** Das Fenster und das Symbol im Infobereich sind da: Ziel und Ordner wählen, sichern, anhalten, Stand sehen, Dateien wiederherstellen; jede Sicherung hat ihren eigenen Zeitplan. Unter Windows ist das Programm zugleich sein Setup, für den Mac gibt es `MatBu.app`. Es fehlen noch Updates, Releases und Dateien, die gerade ein anderes Programm geöffnet hält. Ein Server braucht den Stand mit „Computer von Personen“ (`/api/desktop/v1`).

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

Die Tests gehen einmal durch das ganze Fenster, gegen das echte MatBu aus `server/`. Mit `MATBU_SHOTS=<Ordner>` legen sie Bilder aller Seiten ab. Echte Ordner des Rechners bekommen sie nie zu sehen (`JobPage.Known`).

Pakete:

```powershell
dotnet publish src/MatBuDesktop -c Release -r win-x64 -o publish
```

`publish/MatBuDesktop.exe` ist das Setup (`--quiet --start`, `--update`, `--uninstall --quiet` ohne Fragen). Auf dem Mac mit `-r osx-arm64` und danach `scripts/package-macos.sh`.

Ohne Fenster geht es mit `src/MatBuDesktop.Cli`:

`matbu connect <Adresse>` zeigt eine Adresse und einen Code; dort im Browser anmelden und bestätigen. Dann `matbu add matbu <Ordner> …`, ohne Server `matbu add <Ziel> <Ordner> …`, danach `matbu backup`, `matbu versions`, `matbu restore 1 <Version> <Zielordner>`; `matbu status` zählt die Sicherungen auf. Mit `MATBU_DATA_DIR` benutzt MatBu einen eigenen Datenordner.

## Ohne Server

- Am Ziel entsteht `MatBu/<Computer>`, im selben Format wie bei einem MatBu ([REPOSITORY-FORMAT](https://github.com/Real-TTX/MatBu)). Jeder Computer hat seinen eigenen Ordner, nie schreiben zwei in denselben; Sicherungen eines anderen Computers lassen sich lesen.
- Der Index liegt auf dem Computer, nicht am Ziel. Fehlt er, wird er aus dem Ziel neu gelesen.
- Ist das Ziel nicht da, wartet MatBu. Liegt dort etwas anderes als bisher, schreibt es nichts und fragt.
- Höchstens einmal am Tag räumt MatBu nach einer Sicherung auf: alte Stände gehen (die letzten drei nie, und keiner, solange plötzlich viele Dateien fehlen), ein Teil des Ziels wird gelesen und verglichen.
- Ein NAS wird über den Pfad des Systems benutzt (`\\nas\ordner`, `/Volumes/…`), mit der Anmeldung des Systems; MatBu merkt sich kein Kennwort.
- **Weniger Schutz als mit einem Server:** Wer den Computer in der Hand hat, auch ein Erpressungstrojaner, kann die Sicherungen auf dem Laufwerk löschen. Ein MatBu lässt das nicht zu.

## Was gilt

- Ein Lauf behält seine Nummer, bis die ganze Version am Ziel ist. Bricht die Verbindung ab oder startet einer der beiden Rechner neu, geht er dort weiter, wo er war.
- In einer Version ist unter Windows das Laufwerk der oberste Ordner: `C:\Users\Anna` heißt dort `C/Users/Anna`. Fehlt ein Laufwerk, bleibt sein letzter Stand erhalten.
- Dateien, die nur in der Cloud liegen (OneDrive, iCloud), lädt MatBu nicht herunter. Gab es schon einen Stand von ihnen, bleibt er.
- Wiederhergestellt wird in einen eigenen Ordner, nie über die Originale.
- Das Token des Computers liegt unter Windows verschlüsselt (DPAPI) im Datenordner, auf dem Mac im Schlüsselbund.
