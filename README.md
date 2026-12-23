# MatBu (Desktop)

MatBu für Windows und macOS: sichert Ordner des eigenen Computers auf ein [MatBu](https://github.com/Real-TTX/MatBu), ohne Freigabe auf dem Rechner.

**Stand:** Der Kern ist da (verbinden, sichern, nach einem Abbruch weitermachen, wiederherstellen) und läuft über die Kommandozeile. Fenster, Infobereich, Zeitplan und Setup fehlen noch, ebenso Dateien, die gerade ein anderes Programm geöffnet hält. Der Server braucht den Stand mit „Computer von Personen“ (`/api/desktop/v1`).

## Aufbau

| Ordner | Inhalt |
| --- | --- |
| `server/` | MatBu als Submodul. Benutzt wird nur `server/MatBu.Repository`: derselbe Code zerlegt Dateien auf dem Server und hier in Blöcke. |
| `src/MatBuDesktop.Core` | Modelle, Geschäftslogik, Weg zum Server; keine Oberfläche |
| `src/MatBuDesktop.Cli` | `matbu` für die Kommandozeile |

## Bauen und ausprobieren

```powershell
git clone --recurse-submodules https://github.com/Real-TTX/MatBuDesktop.git
dotnet build src/MatBuDesktop.Cli -c Release
```

`matbu connect <Adresse>` zeigt eine Adresse und einen Code; dort im Browser anmelden und bestätigen. Dann `matbu folders <Ordner> …`, `matbu backup`, `matbu versions`, `matbu restore <Version> <Zielordner>`. Mit `MATBU_DATA_DIR` benutzt MatBu einen eigenen Datenordner.

## Was gilt

- Ein Lauf behält seine Nummer, bis der Server die ganze Version hat. Bricht die Verbindung ab oder startet einer der beiden Rechner neu, geht er dort weiter, wo er war.
- In einer Version ist unter Windows das Laufwerk der oberste Ordner: `C:\Users\Anna` heißt dort `C/Users/Anna`. Fehlt ein Laufwerk, bleibt sein letzter Stand erhalten.
- Dateien, die nur in der Cloud liegen (OneDrive, iCloud), lädt MatBu nicht herunter. Gab es schon einen Stand von ihnen, bleibt er.
- Wiederhergestellt wird in einen eigenen Ordner, nie über die Originale.
- Das Token des Computers liegt unter Windows verschlüsselt (DPAPI) im Datenordner, auf dem Mac im Schlüsselbund.
