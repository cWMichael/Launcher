using System.Diagnostics;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Services;

/// <summary>
/// Startet nur das Control Center (kein Watcher). Watcher-Stop erfolgt nicht automatisch.
/// </summary>
public sealed class CyberCutProService
{
    private static readonly ILogger Logger = LauncherLog.For<CyberCutProService>();

    private static readonly TimeSpan StartSettleDelay = TimeSpan.FromSeconds(2);

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    public static string VersionLabel => CyberCutProPaths.TryReadInstalledVersion();

    public static string DetailLabel =>
        $"v{VersionLabel} · {CyberCutProPaths.InstallRoot}";

    public Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!CyberCutProPaths.IsInstalled)
        {
            return Task.FromResult(ServiceStatus.Create(
                ServiceState.Error,
                "nicht installiert (%LOCALAPPDATA%\\cyberCut-Pro fehlt)"));
        }

        var controlCenterPids = GetControlCenterProcessIds();
        var watcherPids = GetWatcherProcessIds();

        if (controlCenterPids.Count > 0)
        {
            var suffix = watcherPids.Count > 0
                ? $" · Watcher ({watcherPids.Count})"
                : string.Empty;
            return Task.FromResult(ServiceStatus.Create(
                ServiceState.Running,
                $"Control Center Prozess aktiv ({controlCenterPids.Count}){suffix}"));
        }

        if (watcherPids.Count > 0)
        {
            return Task.FromResult(ServiceStatus.Create(
                ServiceState.Starting,
                $"Nur Watcher aktiv ({watcherPids.Count}) — Fenster mit STARTEN/ÖFFNEN"));
        }

        return Task.FromResult(ServiceStatus.Create(ServiceState.Stopped, "gestoppt"));
    }

    public async Task<bool> StartControlCenterAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!CyberCutProPaths.IsInstalled)
            {
                Logger.LogError("cyberCut-Pro nicht installiert: {Path}", CyberCutProPaths.InstallRoot);
                return false;
            }

            var existingCenter = GetControlCenterProcessIds();
            if (existingCenter.Count > 0)
            {
                Logger.LogInformation(
                    "cyberCut-Pro Control Center Prozess vorhanden ({Count}) — UI neu starten",
                    existingCenter.Count);
                await StopControlCenterProcessesAsync(cancellationToken).ConfigureAwait(false);
                await Task.Delay(TimeSpan.FromMilliseconds(800), cancellationToken).ConfigureAwait(false);
            }

            Logger.LogInformation("Starte cyberCut-Pro Control Center UI");
            LaunchControlCenterUi();

            await Task.Delay(StartSettleDelay, cancellationToken).ConfigureAwait(false);

            var after = GetControlCenterProcessIds();
            if (after.Count > 0)
            {
                Logger.LogInformation("cyberCut-Pro Control Center gestartet (PID(s): {Pids})", string.Join(", ", after));
                return true;
            }

            Logger.LogWarning("cyberCut-Pro UI nach Start nicht erkannt (kein Show-Skript-Prozess)");
            return false;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("cyberCut-Pro Start abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "cyberCut-Pro Start fehlgeschlagen");
            return false;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    /// <summary>
    /// Beendet nur Control-Center-Prozesse. Ein laufender Watcher bleibt aktiv.
    /// </summary>
    public async Task<bool> StopControlCenterAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var pids = GetControlCenterProcessIds();
            if (pids.Count == 0)
            {
                Logger.LogInformation("cyberCut-Pro Control Center war nicht aktiv");
                return true;
            }

            await StopControlCenterProcessesAsync(cancellationToken).ConfigureAwait(false);

            if (GetControlCenterProcessIds().Count > 0)
            {
                Logger.LogWarning("cyberCut-Pro Control Center laeuft noch");
                return false;
            }

            Logger.LogInformation("cyberCut-Pro Control Center gestoppt");
            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("cyberCut-Pro Stop abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "cyberCut-Pro Stop fehlgeschlagen");
            return false;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public Task<bool> OpenControlCenterAsync(CancellationToken cancellationToken = default) =>
        StartControlCenterAsync(cancellationToken);

    private static IReadOnlyList<int> GetControlCenterProcessIds() =>
        ProcessQueryHelper.FindProcessIdsByCommandLine(
            "Show-cyberCutProControlCenter.ps1",
            CyberCutProPaths.ProductFolderName);

    private static IReadOnlyList<int> GetWatcherProcessIds() =>
        ProcessQueryHelper.FindProcessIdsByCommandLine(
            "Start-ArtikelFreistellung.ps1",
            CyberCutProPaths.ProductFolderName);

    private static async Task StopControlCenterProcessesAsync(CancellationToken cancellationToken)
    {
        foreach (var pid in GetControlCenterProcessIds())
        {
            cancellationToken.ThrowIfCancellationRequested();
            await ProcessHelper.KillProcessTreeAsync(pid, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// UI direkt starten (ohne .cmd mit -WindowStyle Hidden), damit das Fenster sichtbar wird.
    /// </summary>
    private static void LaunchControlCenterUi()
    {
        var ps = ResolvePowerShellExecutable();
        var script = CyberCutProPaths.ControlCenterScript;
        if (!File.Exists(script))
        {
            throw new FileNotFoundException("Control-Center-Skript fehlt", script);
        }

        var psi = new ProcessStartInfo
        {
            FileName = ps,
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{script}\"",
            WorkingDirectory = CyberCutProPaths.InstallRoot,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        Process.Start(psi);
    }

    private static string ResolvePowerShellExecutable()
    {
        var pwsh7 = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "PowerShell",
            "7",
            "pwsh.exe");
        if (File.Exists(pwsh7))
        {
            return pwsh7;
        }

        var systemRoot = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return Path.Combine(systemRoot, "WindowsPowerShell", "v1.0", "powershell.exe");
    }

    public void OpenInputFolder()
    {
        if (!Directory.Exists(CyberCutProPaths.InputFolder))
        {
            Directory.CreateDirectory(CyberCutProPaths.InputFolder);
        }

        Process.Start(new ProcessStartInfo
        {
            FileName = CyberCutProPaths.InputFolder,
            UseShellExecute = true,
        });
    }
}
