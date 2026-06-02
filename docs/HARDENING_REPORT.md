# Phase 6 — Hardening & Real-World Testing

**Datum:** 18. Mai 2026  
**Projekt:** cyber-Wear Tools Launcher  
**Ziel:** Stabilität unter Fehlerbedingungen, keine neuen Features

---

## 1. Implementierte Härtungen

### Failure Injection / Fehlerdarstellung

| Bereich | Verhalten |
|---------|-----------|
| **Ollama** | Nicht installiert → Status „nicht installiert“; Port belegt → klare Meldung; API Timeout/HTTP/JSON getrennt; `serve` Exit sofort → Abbruch; leere Modellliste = OK |
| **Docker** | `docker.exe` fehlt → Error-Status; Docker Desktop fehlt → Stopped-Hinweis; Engine-Timeout nach 20 min geloggt |
| **cyberFlow** | `.venv` / `python.exe` / `backend/main.py` fehlen → Start abgelehnt; Port 8081 belegt → Abbruch; Health HTTP 5xx im Status |
| **Open WebUI** | Port 3000 fremd belegt → Error; `compose up` Timeout → Abbruch; HTTP-Timeout im Status-Poll |

### Logging

- `LogThrottle` (30 s) für Polling-Fehler im UI-Log
- Technische Details über `Microsoft.Extensions.Logging` (Debug)
- Kurze User-Messages im Status-Feld und Log-Panel
- `LogOperationFailure` für Start/Stop mit Detail im Debug-Log

### Timeouts

- `HttpProbeHelper` mit explizitem Timeout und `TimedOut`-Ergebnis
- Bestehende Service-Timeouts unverändert (Ollama 10 s Start, Docker 20 min, cyberFlow 30 s, Open WebUI 60 s)

### Neue Helper

- `Helpers/LogThrottle.cs`
- `Helpers/HttpProbeHelper.cs` / `HttpProbeResult.cs`
- `Helpers/ProcessExitProbe.cs`

---

## 2. Testmatrix (manuell auf Ziel-PC)

### Ollama

| Test | Erwartung | Code-Pfad |
|------|-----------|-----------|
| Nicht installiert | Status „nicht installiert“, Start=false | `ResolveOllamaExecutable` null |
| Port 11434 blockiert (fremd) | Error „Port belegt“ | `GetStatus` + `StartAsync` |
| API langsam (>5 s) | Starting/Timeout-Hinweis | `HttpProbeHelper.TimedOut` |
| `serve` crasht sofort | Start=false, Log ExitCode | `ProcessExitProbe` |
| Modellliste leer | Running, Info-Log | `GetModelsAsync` |
| Ungültiges JSON | Error „ungültiges JSON“ | `JsonException` in `TryValidateTagsAsync` |

### Docker

| Test | Erwartung |
|------|-----------|
| Desktop fehlt | Status „nicht installiert“ |
| Engine startet nie | Start false nach 20 min |
| docker nicht im PATH | Error-Status |
| compose fehlgeschlagen | Log stderr, Start false |

### cyberFlow

| Test | Erwartung |
|------|-----------|
| `.venv` fehlt | Start false, Log Pfad |
| Port 8081 belegt | Start false |
| Health 500 | Status „Health HTTP 500“ |
| `backend/main.py` fehlt | Start false |

### Open WebUI

| Test | Erwartung |
|------|-----------|
| compose fehlt | Start false |
| compose Timeout | Start false, Timeout-Log |
| Port 3000 belegt | Error im Status |
| HTTP down | Starting |

### Stabilität

| Test | Erwartung |
|------|-----------|
| 20× Start/Stop cyberFlow | Kein UI-Freeze, keine Exception-Leaks |
| Schnelles Mehrfachklicken | Commands blockiert (`AsyncRelayCommand`) |
| Dienst während Polling killen | Status wechselt, kein Crash |
| Docker während Open WebUI beenden | Error/Stopped, UI reagiert |
| Fenster schließen mit laufenden Diensten | Shutdown-Dialog, keine Kill ohne Bestätigung |

---

## 3. Gefundene Fehler (vor Phase 6)

1. Polling-Fehler spamten UI-Log bei dauerhaften Netzwerkproblemen  
2. Ollama: ungültiges JSON und Timeout nicht im Status sichtbar  
3. Port-Konflikt (fremder Prozess) als generisches „Starting“  
4. `ollama serve` Sofort-Crash nicht erkannt  
5. cyberFlow Health 500 nur als „nicht OK“ ohne HTTP-Code  
6. Keine Prüfung auf `backend/main.py` vor Start  
7. Docker ohne `docker.exe` → irreführend „gestoppt“  
8. Open WebUI `compose up` Timeout nicht explizit gefangen  
9. Leere Ollama-Modellliste potenziell als Fehler interpretierbar  

---

## 4. Behoben in Phase 6

Alle Punkte aus Abschnitt 3 adressiert durch gezielte Patches in Services, `HttpProbeHelper`, `ProcessExitProbe`, `LogThrottle` und `MainViewModel`.

---

## 5. Verbleibende Risiken

| Risiko | Schwere | Hinweis |
|--------|---------|---------|
| `netstat` Port→PID auf Windows unvollständig | Mittel | Fremde Prozesse evtl. nicht beendet |
| Detach ohne `Process.Dispose` bei „Dienste weiterlaufen“ | Niedrig | Kleiner Handle-Leak im Launcher-Prozess |
| Docker 20 min Wartezeit blockiert nur den auslösenden Command | Mittel | UI bleibt bedienbar, Busy-State sichtbar |
| Kein automatischer Retry bei transienten Netzwerkfehlern | Niedrig | Bewusst — User startet erneut |
| `HttpClient` nach `DisposeAsync` nicht mehr nutzbar | Niedrig | Nur beim Schließen relevant |

---

## 6. Produktionsrisiken

1. **Feste Pfade** (`C:\Projects\cyberflow`, `cy-Lokale-KI`) — anderer Rechner = manuelle Anpassung  
2. **Kein Installer** — Abhängigkeiten (Python venv, Docker, Ollama) müssen vorher existieren  
3. **Single-User-Pilot** — keine Multi-User-Isolation  
4. **Uvicorn ohne `--reload` im Launcher** — korrekt für Stabilität; Dev-Reload weiter über BAT möglich  

---

## 7. Performance (Idle, Richtwerte)

| Metrik | Erwartung |
|--------|-----------|
| **CPU Idle** | Gering; Polling alle 2 s mit parallelen async Checks (~5 HTTP/Prozess-Aufrufe) |
| **RAM Launcher** | ~80–150 MB (WPF + Material Design); stabil nach Brush-Freeze |
| **RAM nach 1 h Polling** | Kein starker Anstieg (keine Brush-Allokation pro Tick mehr) |
| **UI-Thread** | Nicht blockiert; lange Ops nur während Button-Aktion |

*Exakte Werte auf Ziel-PC mit `dotnet-counters` / Task-Manager messen.*

---

## 8. Build

```powershell
cd C:\Projects\cyber-Wear-Launcher
dotnet build -c Release
```

**Erwartete Warnings:** `async void` in `AsyncRelayCommand.Execute` und `MainWindow.OnClosing` (WPF-üblich).

---

## 9. Bewusst nicht enthalten

- Tray-Icon, Installer, Auto-Updater, Windows-Autostart  
- Automatisierte CI-Integrationstests (nur manuelle Matrix oben)  
