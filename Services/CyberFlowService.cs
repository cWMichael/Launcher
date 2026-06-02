using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Services;

public sealed class CyberFlowService : IAsyncDisposable
{
    public const string ProjectPath = @"C:\Projects\cyberflow";

    public const string VenvPath = @"C:\Projects\cyberflow\.venv\Scripts";

    public const int Port = InternalUrls.FlowPort;

    /// <summary>Lokaler Health-Check (kein hosts-Eintrag nötig).</summary>
    public static string HealthUrl => InternalUrls.FlowHealthLocal;

    /// <summary>Browser-Einstieg: immer Login, nie direkt /app.</summary>
    public static string LoginUrl => InternalUrls.FlowLogin;

    public static string AppUrl => LoginUrl;

    private static readonly string BackendMainPath = Path.Combine(ProjectPath, "backend", "main.py");

    private static readonly TimeSpan HttpProbeTimeout = TimeSpan.FromSeconds(8);

    private static readonly TimeSpan StartReadyTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StopPortFreeTimeout = TimeSpan.FromSeconds(20);

    private static readonly ILogger Logger = LauncherLog.For<CyberFlowService>();

    private readonly OllamaService _ollamaService;

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private readonly HttpClient _httpClient;

    private readonly CancellationTokenSource _disposeCts = new();

    private HiddenProcessHandle? _processHandle;

    public CyberFlowService(OllamaService? ollamaService = null)
    {
        _ollamaService = ollamaService ?? new OllamaService();
        _httpClient = new HttpClient
        {
            Timeout = HttpProbeTimeout,
        };
    }

    public async Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var portActive = PortChecker.IsPortInUse(Port);
            var processRunning = _processHandle is { HasExited: false };

            if (!portActive && !processRunning)
            {
                return ServiceStatus.Create(ServiceState.Stopped, "cyberFlow gestoppt");
            }

            var health = await ProbeHealthAsync(cancellationToken).ConfigureAwait(false);
            if (health.IsHealthy)
            {
                return ServiceStatus.Create(ServiceState.Running, "cyberFlow Health OK");
            }

            if (portActive || processRunning)
            {
                var hint = health.UserHint ?? "Health noch nicht OK";
                return ServiceStatus.Create(ServiceState.Starting, hint);
            }

            if (health.StatusCode is >= 500)
            {
                return ServiceStatus.Create(
                    ServiceState.Error,
                    health.UserHint ?? $"Health HTTP {health.StatusCode}");
            }

            return ServiceStatus.Create(ServiceState.Error, health.UserHint ?? "cyberFlow-Status unklar");
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("cyberFlow GetStatus abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "cyberFlow GetStatus fehlgeschlagen");
            return ServiceStatus.Create(ServiceState.Error, ex.Message);
        }
    }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await GetStatusAsync(cancellationToken).ConfigureAwait(false);
            if (current.State == ServiceState.Running)
            {
                Logger.LogInformation("cyberFlow läuft bereits");
                return true;
            }

            var ollamaStatus = await _ollamaService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            if (ollamaStatus.State != ServiceState.Running)
            {
                Logger.LogError(
                    "Ollama-Voraussetzung nicht erfüllt: {State} — {Message}",
                    ollamaStatus.State,
                    ollamaStatus.Message);
                return false;
            }

            if (!Directory.Exists(ProjectPath))
            {
                Logger.LogError("cyberFlow-Projektordner fehlt: {Path}", ProjectPath);
                return false;
            }

            var pythonExe = Path.Combine(VenvPath, "python.exe");
            if (!File.Exists(pythonExe))
            {
                Logger.LogError("Python venv nicht gefunden: {Path}", pythonExe);
                return false;
            }

            if (!File.Exists(BackendMainPath))
            {
                Logger.LogError("backend/main.py nicht gefunden: {Path}", BackendMainPath);
                return false;
            }

            if (PortChecker.IsPortInUse(Port) &&
                (await GetStatusAsync(cancellationToken).ConfigureAwait(false)).State != ServiceState.Running)
            {
                Logger.LogError("Port {Port} ist belegt, cyberFlow kann nicht starten", Port);
                return false;
            }

            await DisposeProcessHandleAsync().ConfigureAwait(false);

            var environment = new Dictionary<string, string>
            {
                ["PYTHONPATH"] = ProjectPath,
            };

            Logger.LogInformation("Starte cyberFlow uvicorn auf Port {Port}", Port);

            _processHandle = await ProcessHelper.StartHiddenAsync(
                    pythonExe,
                    "-m uvicorn backend.main:app --host 0.0.0.0 --port 8081",
                    ProjectPath,
                    cancellationToken,
                    environment)
                .ConfigureAwait(false);

            var portReady = await PortChecker.WaitForPortListeningAsync(
                    Port,
                    StartReadyTimeout,
                    cancellationToken,
                    TimeSpan.FromMilliseconds(500))
                .ConfigureAwait(false);

            if (!portReady)
            {
                Logger.LogError("cyberFlow-Port {Port} nicht rechtzeitig bereit", Port);
                await DisposeProcessHandleAsync().ConfigureAwait(false);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
                return false;
            }

            var healthAfterStart = await ProbeHealthAsync(cancellationToken).ConfigureAwait(false);
            if (!healthAfterStart.IsHealthy)
            {
                Logger.LogError(
                    "cyberFlow Health nach Start nicht OK: {Hint} (HTTP {Code})",
                    healthAfterStart.UserHint,
                    healthAfterStart.StatusCode);
                await DisposeProcessHandleAsync().ConfigureAwait(false);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
                return false;
            }

            Logger.LogInformation("cyberFlow gestartet (PID {Pid})", _processHandle.ProcessId);
            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("cyberFlow Start abgebrochen");
            await DisposeProcessHandleAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "cyberFlow Start fehlgeschlagen");
            await DisposeProcessHandleAsync().ConfigureAwait(false);
            return false;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<bool> StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Logger.LogInformation("Stoppe cyberFlow");

            var rootPid = _processHandle?.ProcessId;
            await DisposeProcessHandleAsync().ConfigureAwait(false);

            if (rootPid.HasValue)
            {
                await ProcessHelper.KillProcessTreeAsync(rootPid.Value, cancellationToken)
                    .ConfigureAwait(false);
            }

            // Auch wenn außerhalb des Launchers gestartet (start_engine.bat / START.bat)
            var killedByPort = await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken)
                .ConfigureAwait(false);
            if (!killedByPort)
            {
                Logger.LogWarning("KillProcessByPort Port {Port} unvollständig — erneuter Versuch", Port);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
            }

            var portFree = await PortChecker.WaitForPortFreeAsync(
                    Port,
                    StopPortFreeTimeout,
                    cancellationToken,
                    TimeSpan.FromMilliseconds(500))
                .ConfigureAwait(false);

            if (!portFree)
            {
                Logger.LogWarning("cyberFlow-Port {Port} nach Stop noch belegt", Port);
                return false;
            }

            if (PortChecker.IsPortInUse(Port))
            {
                Logger.LogWarning("cyberFlow-Port {Port} weiterhin aktiv", Port);
                return false;
            }

            Logger.LogInformation("cyberFlow gestoppt");
            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("cyberFlow Stop abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "cyberFlow Stop fehlgeschlagen");
            return false;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void OpenInBrowser()
    {
        try
        {
            Logger.LogInformation("Öffne cyberFlow im Browser: {Url}", LoginUrl);
            Process.Start(new ProcessStartInfo
            {
                FileName = LoginUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Browser konnte nicht geöffnet werden: {Url}", LoginUrl);
            throw;
        }
    }

    public ValueTask DisposeAsync() => DisposeAsync(terminateManagedProcess: true);

    public async ValueTask DisposeAsync(bool terminateManagedProcess)
    {
        await _disposeCts.CancelAsync().ConfigureAwait(false);

        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (terminateManagedProcess)
            {
                await DisposeProcessHandleAsync().ConfigureAwait(false);
            }
            else
            {
                DetachProcessHandleWithoutTermination();
            }
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
        }

        _httpClient.Dispose();
        _disposeCts.Dispose();
    }

    private void DetachProcessHandleWithoutTermination()
    {
        if (_processHandle is null)
        {
            return;
        }

        Logger.LogInformation(
            "cyberFlow-Handle wird losgelöst (PID {Pid} läuft weiter)",
            _processHandle.ProcessId);
        _processHandle = null;
    }

    private async Task DisposeProcessHandleAsync()
    {
        if (_processHandle is null)
        {
            return;
        }

        try
        {
            await _processHandle.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "cyberFlow Prozess-Handle Dispose fehlgeschlagen");
        }
        finally
        {
            _processHandle = null;
        }
    }

    private async Task<HealthProbeResult> ProbeHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token);

            var probe = await HttpProbeHelper
                .GetAsync(_httpClient, HealthUrl, HttpProbeTimeout, linked.Token)
                .ConfigureAwait(false);

            if (probe.IsTimeout)
            {
                Logger.LogWarning("cyberFlow Health Timeout ({Seconds}s)", HttpProbeTimeout.TotalSeconds);
                return new HealthProbeResult(false, null, $"Health Timeout ({HttpProbeTimeout.TotalSeconds:F0}s)");
            }

            if (!probe.IsSuccess)
            {
                var hint = probe.StatusCode.HasValue
                    ? $"Health HTTP {probe.StatusCode}"
                    : probe.ErrorMessage ?? "Health nicht erreichbar";
                Logger.LogDebug("cyberFlow Health: {Hint}", hint);
                return new HealthProbeResult(false, probe.StatusCode, hint);
            }

            if (string.IsNullOrWhiteSpace(probe.BodySnippet))
            {
                return new HealthProbeResult(false, probe.StatusCode, "Health: leere Antwort");
            }

            using var document = JsonDocument.Parse(probe.BodySnippet);
            if (document.RootElement.TryGetProperty("status", out var statusElement))
            {
                var status = statusElement.GetString();
                if (string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return new HealthProbeResult(true, probe.StatusCode, null);
                }

                return new HealthProbeResult(false, probe.StatusCode, $"Health status={status}");
            }

            return new HealthProbeResult(false, probe.StatusCode, "Health: ungültiges JSON");
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "cyberFlow Health: JSON ungültig");
            return new HealthProbeResult(false, null, "Health: ungültiges JSON");
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "cyberFlow Health-Check fehlgeschlagen");
            return new HealthProbeResult(false, null, "Health nicht erreichbar");
        }
    }

    private readonly record struct HealthProbeResult(bool IsHealthy, int? StatusCode, string? UserHint);
}
