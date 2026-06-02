using System.Diagnostics;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Services;

public sealed class DockerService
{
    public const string DockerDesktopPath = @"C:\Program Files\Docker\Docker\Docker Desktop.exe";

    private static readonly TimeSpan DockerInfoTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan EngineReadyPollInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan EngineStartMaxWait = TimeSpan.FromSeconds(120);

    private static readonly string[] DockerExecutableCandidates =
    [
        @"C:\Program Files\Docker\Docker\resources\bin\docker.exe",
        @"C:\Program Files\Docker\Docker\resources\docker.exe",
        "docker",
    ];

    private static readonly ILogger Logger = LauncherLog.For<DockerService>();

    private readonly SemaphoreSlim _startGate = new(1, 1);

    public async Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (ResolveDockerExecutable() is null)
            {
                return ServiceStatus.Create(
                    ServiceState.Error,
                    "docker.exe nicht im PATH");
            }

            if (!File.Exists(DockerDesktopPath) && !IsDockerDesktopProcessRunning())
            {
                return ServiceStatus.Create(
                    ServiceState.Stopped,
                    "Docker Desktop nicht installiert");
            }

            var desktopRunning = IsDockerDesktopProcessRunning();

            if (await IsEngineReadyAsync(cancellationToken).ConfigureAwait(false))
            {
                return ServiceStatus.Create(ServiceState.Running, "Docker Engine bereit");
            }

            if (desktopRunning)
            {
                return ServiceStatus.Create(ServiceState.Starting, "Docker Desktop läuft, Engine noch nicht bereit");
            }

            return ServiceStatus.Create(ServiceState.Stopped, "Docker gestoppt");
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("Docker GetStatus abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Docker GetStatus fehlgeschlagen");
            return ServiceStatus.Create(ServiceState.Error, ex.Message);
        }
    }

    public async Task<bool> StartDockerDesktopAsync(CancellationToken cancellationToken = default)
    {
        await _startGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await IsEngineReadyAsync(cancellationToken).ConfigureAwait(false))
            {
                Logger.LogInformation("Docker Engine läuft bereits");
                return true;
            }

            if (!IsDockerDesktopProcessRunning())
            {
                if (!File.Exists(DockerDesktopPath))
                {
                    Logger.LogError("Docker Desktop nicht gefunden: {Path}", DockerDesktopPath);
                    return false;
                }

                Logger.LogInformation("Starte Docker Desktop: {Path}", DockerDesktopPath);
                StartDockerDesktopProcess();
            }
            else
            {
                Logger.LogInformation("Docker Desktop-Prozess läuft bereits, warte auf Engine");
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(EngineStartMaxWait);

            while (true)
            {
                timeoutCts.Token.ThrowIfCancellationRequested();

                if (await IsEngineReadyAsync(timeoutCts.Token).ConfigureAwait(false))
                {
                    Logger.LogInformation("Docker Engine ist bereit");
                    return true;
                }

                Logger.LogDebug(
                    "Docker Engine noch nicht bereit, erneute Prüfung in {Seconds}s",
                    EngineReadyPollInterval.TotalSeconds);

                await Task.Delay(EngineReadyPollInterval, timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogError(
                "Docker Engine Start-Timeout nach {Minutes} Minuten",
                EngineStartMaxWait.TotalMinutes);
            return false;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("Docker Desktop Start abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Docker Desktop Start fehlgeschlagen");
            return false;
        }
        finally
        {
            _startGate.Release();
        }
    }

    public async Task<bool> IsEngineReadyAsync(CancellationToken cancellationToken = default)
    {
        var executable = ResolveDockerExecutable();
        if (executable is null)
        {
            Logger.LogWarning("docker.exe nicht gefunden");
            return false;
        }

        try
        {
            // --format "{{.ServerVersion}}" liefert nur die Engine-Version (z.B. "29.4.3"),
            // ist deutlich schneller als das volle docker info und gibt eindeutige Wahrheit:
            // ExitCode 0 + non-empty stdout = Server (Engine) ist erreichbar.
            // ExitCode 0 mit leerem stdout (rare) oder ExitCode != 0 = nicht ready.
            var result = await ProcessHelper.RunCommandCaptureAsync(
                    executable,
                    "info --format \"{{.ServerVersion}}\"",
                    DockerInfoTimeout,
                    cancellationToken)
                .ConfigureAwait(false);

            var stdout = result.StandardOutput.Trim();
            var stderr = result.StandardError.Trim();

            if (result.ExitCode == 0 && !string.IsNullOrEmpty(stdout))
            {
                Logger.LogDebug("docker info ok, ServerVersion: {Version}", stdout);
                return true;
            }

            // Stderr immer logged (auf Info-Level, damit es im Launcher-Log sichtbar wird),
            // damit man auf den ersten Blick sieht WARUM die Engine nicht ready ist
            // (z.B. "Cannot connect to the Docker daemon", "permission denied" etc.).
            if (!string.IsNullOrEmpty(stderr))
            {
                Logger.LogInformation(
                    "docker info nicht bereit (ExitCode {Code}): {Error}",
                    result.ExitCode,
                    stderr);
            }
            else
            {
                Logger.LogDebug(
                    "docker info ExitCode {Code}, stdout leer",
                    result.ExitCode);
            }

            return false;
        }
        catch (TimeoutException ex)
        {
            Logger.LogWarning(ex, "docker info Timeout nach {Seconds}s", DockerInfoTimeout.TotalSeconds);
            return false;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "docker info fehlgeschlagen");
            return false;
        }
    }

    internal static string? ResolveDockerExecutable()
    {
        foreach (var candidate in DockerExecutableCandidates)
        {
            if (candidate.Contains(Path.DirectorySeparatorChar) || candidate.Contains('/'))
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }

                continue;
            }

            var resolved = ResolveFromPath(candidate);
            if (resolved is not null)
            {
                return resolved;
            }
        }

        return null;
    }

    private static void StartDockerDesktopProcess()
    {
        var started = Process.Start(new ProcessStartInfo
        {
            FileName = DockerDesktopPath,
            UseShellExecute = true,
        });

        if (started is null)
        {
            throw new InvalidOperationException($"Docker Desktop konnte nicht gestartet werden: {DockerDesktopPath}");
        }

        Logger.LogInformation("Docker Desktop gestartet (PID {Pid})", started.Id);
        started.Dispose();
    }

    private static bool IsDockerDesktopProcessRunning() =>
        ProcessHelper.IsProcessRunning("Docker Desktop") ||
        ProcessHelper.IsProcessRunning("com.docker.backend");

    private static string? ResolveFromPath(string fileName)
    {
        var pathValue = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathValue))
        {
            return null;
        }

        foreach (var directory in pathValue.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = directory.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                continue;
            }

            var fullPath = Path.Combine(trimmed, fileName);
            if (File.Exists(fullPath))
            {
                return fullPath;
            }

            if (!fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                var withExe = Path.Combine(trimmed, fileName + ".exe");
                if (File.Exists(withExe))
                {
                    return withExe;
                }
            }
        }

        return null;
    }
}
