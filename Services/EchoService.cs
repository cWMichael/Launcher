using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Services;

public sealed class EchoService : IAsyncDisposable
{
    public const string BackendDir  = @"C:\ECHO\App\backend";
    public const string PythonWExe  = @"C:\ECHO\App\backend\.venv\Scripts\pythonw.exe";
    public const int    Port        = InternalUrls.EchoPort;

    public static string HealthUrl  => InternalUrls.EchoHealthLocal;
    public static string BrowserUrl => InternalUrls.EchoSplash;

    private static readonly TimeSpan HttpProbeTimeout  = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan StartReadyTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan StopPortFreeTimeout = TimeSpan.FromSeconds(20);

    private static readonly ILogger Logger = LauncherLog.For<EchoService>();

    private readonly OllamaService _ollamaService;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly HttpClient    _httpClient;
    private readonly CancellationTokenSource _disposeCts = new();

    private HiddenProcessHandle? _processHandle;

    public EchoService(OllamaService? ollamaService = null)
    {
        _ollamaService = ollamaService ?? new OllamaService();
        _httpClient = new HttpClient { Timeout = HttpProbeTimeout };
    }

    // ── Status ────────────────────────────────────────────────────────────────

    public async Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var portActive    = PortChecker.IsPortInUse(Port);
            var processActive = _processHandle is { HasExited: false };

            if (!portActive && !processActive)
                return ServiceStatus.Create(ServiceState.Stopped, "ECHO gestoppt");

            var health = await ProbeHealthAsync(cancellationToken).ConfigureAwait(false);
            if (health.IsHealthy)
                return ServiceStatus.Create(ServiceState.Running, "ECHO bereit");

            if (portActive || processActive)
                return ServiceStatus.Create(ServiceState.Starting, health.UserHint ?? "ECHO startet…");

            return ServiceStatus.Create(ServiceState.Error, health.UserHint ?? "ECHO-Status unklar");
        }
        catch (OperationCanceledException) { Logger.LogInformation("ECHO GetStatus abgebrochen"); throw; }
        catch (Exception ex)              { Logger.LogError(ex, "ECHO GetStatus fehlgeschlagen"); return ServiceStatus.Create(ServiceState.Error, ex.Message); }
    }

    // ── Start ─────────────────────────────────────────────────────────────────

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = await GetStatusAsync(cancellationToken).ConfigureAwait(false);
            if (current.State == ServiceState.Running)
            {
                Logger.LogInformation("ECHO läuft bereits");
                return true;
            }

            // Ollama muss laufen
            var ollamaStatus = await _ollamaService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
            if (ollamaStatus.State != ServiceState.Running)
            {
                Logger.LogError("Ollama-Voraussetzung nicht erfüllt: {State} — {Message}",
                    ollamaStatus.State, ollamaStatus.Message);
                return false;
            }

            if (!Directory.Exists(BackendDir))
            {
                Logger.LogError("ECHO Backend-Verzeichnis fehlt: {Path}", BackendDir);
                return false;
            }

            if (!File.Exists(PythonWExe))
            {
                Logger.LogError("ECHO Python venv nicht gefunden: {Path}", PythonWExe);
                return false;
            }

            if (PortChecker.IsPortInUse(Port))
            {
                Logger.LogError("Port {Port} bereits belegt — ECHO kann nicht starten", Port);
                return false;
            }

            await DisposeProcessHandleAsync().ConfigureAwait(false);

            var environment = new Dictionary<string, string>
            {
                ["ECHO_KNOWLEDGE_ROOT"]               = @"C:\ECHO\Knowledge",
                ["ECHO_INDEX_PATH"]                   = @"C:\ECHO\Knowledge\Index\knowledge_index.json",
                ["ECHO_LOG_ROOT"]                     = @"C:\ECHO\App\logs",
                ["ECHO_LLM_GENERATION_ENABLED"]       = "true",
                ["ECHO_LLM_MODEL_NAME"]               = "qwen3:32b",
                ["ECHO_ANALYST_LLM_ENABLED"]          = "true",
                ["ECHO_ANALYST_LLM_MODEL_NAME"]       = "qwen3:32b",
                ["ECHO_EMBEDDING_ENABLED"]            = "true",
                ["ECHO_WEB_SEARCH__ENABLED"]          = "true",
                ["ECHO_RETRIEVAL_STALE_PENALTY_ENABLED"] = "false",
                ["ECHO_TTS__ENABLED"]                 = "true",
                ["ECHO_TTS__PROVIDER"]                = "edge",
                ["ECHO_TTS__EDGE_VOICE"]              = "de-DE-SeraphinaMultilingualNeural",
                ["ECHO_STT__ENABLED"]                 = "true",
                ["ECHO_STT__DEVICE"]                  = "cpu",
                ["ECHO_STT__COMPUTE_TYPE"]            = "int8",
                ["ECHO_METRICS__GPU_SNAPSHOT"]        = "true",
                ["HF_HOME"]                           = @"C:\ECHO\Models\hf-cache",
                ["HUGGINGFACE_HUB_CACHE"]             = @"C:\ECHO\Models\hf-cache",
                ["HF_HUB_OFFLINE"]                    = "1",
            };

            Logger.LogInformation("Starte ECHO Backend (uvicorn) auf Port {Port}", Port);

            _processHandle = await ProcessHelper.StartHiddenAsync(
                    PythonWExe,
                    "-m uvicorn app.main:app --host 0.0.0.0 --port 8000",
                    BackendDir,
                    cancellationToken,
                    environment)
                .ConfigureAwait(false);

            var portReady = await PortChecker.WaitForPortListeningAsync(
                    Port, StartReadyTimeout, cancellationToken,
                    TimeSpan.FromMilliseconds(500))
                .ConfigureAwait(false);

            if (!portReady)
            {
                Logger.LogError("ECHO-Port {Port} nicht rechtzeitig bereit", Port);
                await DisposeProcessHandleAsync().ConfigureAwait(false);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
                return false;
            }

            var healthAfterStart = await ProbeHealthAsync(cancellationToken).ConfigureAwait(false);
            if (!healthAfterStart.IsHealthy)
            {
                Logger.LogError("ECHO Health nach Start nicht OK: {Hint}", healthAfterStart.UserHint);
                await DisposeProcessHandleAsync().ConfigureAwait(false);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
                return false;
            }

            Logger.LogInformation("ECHO gestartet (PID {Pid}) — wärme qwen3:32b vor", _processHandle.ProcessId);

            // qwen3:32b fire-and-forget vorwärmen
            _ = Task.Run(() => WarmupModelAsync(), CancellationToken.None);

            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("ECHO Start abgebrochen");
            await DisposeProcessHandleAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "ECHO Start fehlgeschlagen");
            await DisposeProcessHandleAsync().ConfigureAwait(false);
            return false;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    // ── Stop ──────────────────────────────────────────────────────────────────

    public async Task<bool> StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Logger.LogInformation("Stoppe ECHO");

            var rootPid = _processHandle?.ProcessId;
            await DisposeProcessHandleAsync().ConfigureAwait(false);

            if (rootPid.HasValue)
                await ProcessHelper.KillProcessTreeAsync(rootPid.Value, cancellationToken).ConfigureAwait(false);

            var killedByPort = await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
            if (!killedByPort)
            {
                Logger.LogWarning("KillProcessByPort Port {Port} unvollständig — erneuter Versuch", Port);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
            }

            var portFree = await PortChecker.WaitForPortFreeAsync(
                    Port, StopPortFreeTimeout, cancellationToken,
                    TimeSpan.FromMilliseconds(500))
                .ConfigureAwait(false);

            if (!portFree)
            {
                Logger.LogWarning("ECHO-Port {Port} nach Stop noch belegt", Port);
                return false;
            }

            Logger.LogInformation("ECHO gestoppt");
            return true;
        }
        catch (OperationCanceledException) { Logger.LogWarning("ECHO Stop abgebrochen"); throw; }
        catch (Exception ex)              { Logger.LogError(ex, "ECHO Stop fehlgeschlagen"); return false; }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    // ── Browser ───────────────────────────────────────────────────────────────

    public void OpenInBrowser()
    {
        Logger.LogInformation("Öffne ECHO im Browser: {Url}", BrowserUrl);
        Process.Start(new ProcessStartInfo { FileName = BrowserUrl, UseShellExecute = true });
    }

    // ── Dispose ───────────────────────────────────────────────────────────────

    public ValueTask DisposeAsync() => DisposeAsync(terminateManagedProcess: true);

    public async ValueTask DisposeAsync(bool terminateManagedProcess)
    {
        await _disposeCts.CancelAsync().ConfigureAwait(false);
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (terminateManagedProcess)
                await DisposeProcessHandleAsync().ConfigureAwait(false);
            else
                _processHandle = null;
        }
        finally
        {
            _lifecycleGate.Release();
            _lifecycleGate.Dispose();
        }
        _httpClient.Dispose();
        _disposeCts.Dispose();
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    private static void WarmupModelAsync()
    {
        try
        {
            var ollamaExe = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "Ollama", "ollama.exe");

            if (!File.Exists(ollamaExe))
                return;

            var psi = new ProcessStartInfo
            {
                FileName        = ollamaExe,
                Arguments       = "run qwen3:32b \".\" --keepalive -1",
                WindowStyle     = ProcessWindowStyle.Hidden,
                CreateNoWindow  = true,
                UseShellExecute = false,
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(30_000);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "qwen3:32b Warmup fehlgeschlagen — kein kritischer Fehler");
        }
    }

    private async Task DisposeProcessHandleAsync()
    {
        if (_processHandle is null) return;
        try   { await _processHandle.DisposeAsync().ConfigureAwait(false); }
        catch (Exception ex) { Logger.LogWarning(ex, "ECHO Prozess-Handle Dispose fehlgeschlagen"); }
        finally { _processHandle = null; }
    }

    private async Task<HealthProbeResult> ProbeHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);

            // maxBodyChars: 0 = vollständige Antwort lesen (ECHO Health ist > 512 Zeichen)
            var probe = await HttpProbeHelper
                .GetAsync(_httpClient, HealthUrl, HttpProbeTimeout, linked.Token, maxBodyChars: 0)
                .ConfigureAwait(false);

            if (probe.IsTimeout)
                return new HealthProbeResult(false, null, $"Health Timeout ({HttpProbeTimeout.TotalSeconds:F0}s)");

            if (!probe.IsSuccess)
            {
                var hint = probe.StatusCode.HasValue
                    ? $"Health HTTP {probe.StatusCode}"
                    : probe.ErrorMessage ?? "Health nicht erreichbar";
                return new HealthProbeResult(false, probe.StatusCode, hint);
            }

            // HTTP 200 — versuche JSON zu parsen, aber akzeptiere auch bei Parse-Fehler
            if (!string.IsNullOrWhiteSpace(probe.BodySnippet))
            {
                try
                {
                    using var document = JsonDocument.Parse(probe.BodySnippet);
                    if (document.RootElement.TryGetProperty("status", out var statusElement))
                    {
                        var status = statusElement.GetString();
                        return string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase)
                            ? new HealthProbeResult(true, probe.StatusCode, null)
                            : new HealthProbeResult(false, probe.StatusCode, $"Health status={status}");
                    }
                }
                catch (JsonException)
                {
                    // JSON nicht parsbar — aber HTTP 200 ist trotzdem ein gutes Zeichen
                    Logger.LogDebug("ECHO Health: JSON nicht parsbar, akzeptiere HTTP 200");
                }
            }

            // Fallback: HTTP 200 = ECHO läuft
            return new HealthProbeResult(true, probe.StatusCode, null);
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        { throw; }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "ECHO Health-Check fehlgeschlagen");
            return new HealthProbeResult(false, null, "Health nicht erreichbar");
        }
    }

    private readonly record struct HealthProbeResult(bool IsHealthy, int? StatusCode, string? UserHint);
}
