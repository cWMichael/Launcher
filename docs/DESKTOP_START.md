# Desktop-Start — cyberFlow Launcher

## Build (einmalig / nach Änderungen)

Voraussetzung: [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) auf dem Rechner.

```powershell
cd C:\Projects\cyber-Wear-Launcher
.\scripts\publish-desktop.ps1
```

Alternativ manuell:

```powershell
dotnet publish -c Release -r win-x64 --self-contained false /p:PublishSingleFile=true -o publish\win-x64
```

## Erzeugte Dateien

| Pfad | Beschreibung |
|------|----------------|
| `publish\win-x64\CyberWearLauncher.exe` | Release-Single-File (framework-dependent) |
| `publish\win-x64\Assets\icon.ico` | Icon (Content) |
| `%USERPROFILE%\Desktop\cyberFlow.lnk` | Desktop-Verknüpfung |

Der Launcher erstellt die Verknüpfung beim ersten Start ebenfalls automatisch (Ziel = aktuelle EXE).

## Desktop-Verknüpfung

| Eigenschaft | Wert |
|-------------|------|
| Name | `cyberFlow.lnk` |
| Ziel | `CyberWearLauncher.exe` |
| Icon | cyber-Wear Icon (eingebettet in EXE via `Assets\icon.ico`) |
| Arbeitsverzeichnis | Publish-Ordner |

## Start-Flow

1. Doppelklick **cyberFlow** auf dem Desktop  
2. Launcher öffnet (nur eine Instanz — Doppelstart wird blockiert)  
3. Status-Anzeige (Ollama, Docker, cyberFlow, Open WebUI)  
4. **Alle starten** (manuell)  
5. **cyberFlow öffnen** → `http://localhost:8081/login` (nie `:8000`, nie direkt `/app`)
6. **KI-Chat** → `http://192.168.20.106:3000`

cyberFlow-Prozesse starten ohne sichtbares Konsolenfenster (`CreateNoWindow`).

## Test-Matrix

| Szenario | Erwartung |
|----------|-----------|
| Windows-Neustart, Desktop-Doppelklick | Launcher startet |
| 10× Doppelklick schnell hintereinander | Nur ein Launcher-Fenster |
| Docker/Ollama/cyberFlow bereits aktiv | Status „läuft“, kein Doppel-Start auf belegtem Port |
| Port 8081 belegt (fremd) | cyberFlow-Start schlägt fehl, Log-Hinweis |
| Nach Publish: EXE direkt starten | Desktop-Link wird aktualisiert |

## Bekannte Restrisiken

- **.NET 8 Desktop Runtime** muss auf dem Ziel-PC installiert sein (`--self-contained false`).
- Pfade **cyberflow** / **cy-Lokale-KI** sind hardcoded (`C:\Projects\...`) — anderer Installationsort erfordert Anpassung in `CyberFlowService` / `OpenWebUIService`.
- **Docker Desktop** muss installiert sein für Open WebUI; Start kann mehrere Minuten dauern.
- Desktop-Link zeigt nach Verschieben der EXE auf einen anderen Ordner beim nächsten Launcher-Start auf das neue Ziel.
- Automatischer Browser-Start nach „Alle starten“ erfolgt **nicht** — bewusst manuell über „cyberFlow öffnen“.
