using System.Diagnostics;
using System.Net.Http;
using System.Text.Json;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Services;

public sealed class OllamaService : IAsyncDisposable
{
    public const string OllamaUrl = "http://localhost:11434";

    public const int OllamaPort = 11434;

    private const string TagsUrl = "http://localhost:11434/api/tags";

    /// <summary>Body fuer /api/tags vollstaendig lesen (GetModels braucht den ganzen JSON).</summary>
    private const int TagsApiMaxBodyChars = 0;

    /// <summary>Body-Snippet fuer den Status-Probe — wir brauchen nur die ersten paar hundert Zeichen
    /// um "models" zu finden. Spart Allokation bei vielen Modellen.</summary>
    private const int StatusProbeMaxBodyChars = 1024;

    private static readonly TimeSpan HttpProbeTimeout = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan StartHealthTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan StopPortFreeTimeout = TimeSpan.FromSeconds(15);

    private static readonly string[] OllamaExecutableCandidates =
    [
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "Ollama",
            "ollama.exe"),
        @"C:\Program Files\Ollama\ollama.exe",
        "ollama",
    ];

    private static readonly ILogger Logger = LauncherLog.For<OllamaService>();

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private readonly HttpClient _httpClient;

    private readonly CancellationTokenSource _disposeCts = new();

    private HiddenProcessHandle? _serveHandle;

    public OllamaService()
    {
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30),
        };
    }

    public async Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var portActive = PortChecker.IsPortInUse(OllamaPort);
            var processRunning = ProcessHelper.IsProcessRunning("ollama");

            if (ResolveOllamaExecutable() is null && !portActive && !processRunning)
            {
                return ServiceStatus.Create(ServiceState.Stopped, "Ollama nicht installiert");
            }

            if (!portActive && !processRunning)
            {
                return ServiceStatus.Create(ServiceState.Stopped, "Ollama gestoppt");
            }

            var api = await ProbeTagsApiAsync(cancellationToken).ConfigureAwait(false);
            if (api.IsReachable)
            {
                return ServiceStatus.Create(ServiceState.Running, api.StatusMessage);
            }

            if (portActive)
            {
                return ServiceStatus.Create(
                    ServiceState.Error,
                    api.UserHint ?? "Port 11434 bereits belegt");
            }

            if (processRunning)
            {
                var hint = api.UserHint ?? "API noch nicht bereit";
                return ServiceStatus.Create(ServiceState.Starting, hint);
            }

            return ServiceStatus.Create(ServiceState.Error, api.UserHint ?? "Ollama gestoppt");
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("Ollama GetStatus abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Ollama GetStatus fehlgeschlagen");
            return ServiceStatus.Create(ServiceState.Error, ex.Message);
        }
    }

    public async Task<bool> StartAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var api = await ProbeTagsApiAsync(cancellationToken).ConfigureAwait(false);
            if (api.IsReachable)
            {
                Logger.LogInformation(
                    "Ollama API bereits erreichbar (HTTP {Code}) — kein ollama serve Start",
                    api.HttpStatus);
                return true;
            }

            var portActive = PortChecker.IsPortInUse(OllamaPort);
            var processRunning = ProcessHelper.IsProcessRunning("ollama");

            if (portActive)
            {
                Logger.LogWarning(
                    "Port {Port} bereits belegt — kein weiterer ollama serve Start. Hinweis: {Hint}",
                    OllamaPort,
                    api.UserHint ?? "API nicht erreichbar");
                return false;
            }

            var executable = ResolveOllamaExecutable();
            if (executable is null)
            {
                Logger.LogError("ollama.exe nicht gefunden — Installation oder PATH prüfen");
                return false;
            }

            if (processRunning)
            {
                Logger.LogInformation(
                    "ollama-Prozess laeuft, Port {Port} noch frei — starte serve",
                    OllamaPort);
            }

            await DisposeServeHandleAsync().ConfigureAwait(false);

            Logger.LogInformation("Starte Ollama: {Path} serve", executable);
            _serveHandle = await ProcessHelper.StartHiddenAsync(
                    executable,
                    "serve",
                    workingDirectory: null,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var (stillRunning, earlyExitCode) = await ProcessExitProbe.WaitForEarlyExitAsync(
                    _serveHandle.Process,
                    TimeSpan.FromSeconds(2),
                    cancellationToken)
                .ConfigureAwait(false);

            if (!stillRunning)
            {
                Logger.LogError(
                    "ollama serve beendet sich sofort (ExitCode {Code})",
                    earlyExitCode?.ToString() ?? "unbekannt");
                await DisposeServeHandleAsync().ConfigureAwait(false);
                return false;
            }

            var portReady = await PortChecker.WaitForPortListeningAsync(
                    OllamaPort,
                    StartHealthTimeout,
                    cancellationToken,
                    TimeSpan.FromMilliseconds(500))
                .ConfigureAwait(false);

            if (!portReady)
            {
                Logger.LogError("Ollama-Port {Port} nicht innerhalb von {Seconds}s bereit", OllamaPort, StartHealthTimeout.TotalSeconds);
                await DisposeServeHandleAsync().ConfigureAwait(false);
                return false;
            }

            var afterStart = await ProbeTagsApiAsync(cancellationToken).ConfigureAwait(false);
            if (!afterStart.IsReachable)
            {
                Logger.LogError(
                    "Ollama API antwortet unerwartet nach serve-Start: {Hint}",
                    afterStart.UserHint ?? "unbekannt");
                await DisposeServeHandleAsync().ConfigureAwait(false);
                return false;
            }

            Logger.LogInformation("Ollama erfolgreich gestartet (PID {Pid})", _serveHandle.ProcessId);
            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("Ollama Start abgebrochen");
            await DisposeServeHandleAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Ollama Start fehlgeschlagen");
            await DisposeServeHandleAsync().ConfigureAwait(false);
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
            Logger.LogInformation("Stoppe Ollama");

            await DisposeServeHandleAsync().ConfigureAwait(false);

            var killedOnPort = await ProcessHelper.KillProcessByPortAsync(OllamaPort, cancellationToken)
                .ConfigureAwait(false);

            if (ProcessHelper.IsProcessRunning("ollama"))
            {
                var pids = Process.GetProcessesByName("ollama");
                try
                {
                    foreach (var process in pids)
                    {
                        await ProcessHelper.KillProcessTreeAsync(process.Id, cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                finally
                {
                    foreach (var process in pids)
                    {
                        process.Dispose();
                    }
                }
            }

            var portFree = await PortChecker.WaitForPortFreeAsync(
                    OllamaPort,
                    StopPortFreeTimeout,
                    cancellationToken,
                    TimeSpan.FromMilliseconds(500))
                .ConfigureAwait(false);

            if (!portFree)
            {
                Logger.LogWarning("Ollama-Port {Port} nach Stop noch belegt", OllamaPort);
                return false;
            }

            if (!killedOnPort && ProcessHelper.IsProcessRunning("ollama"))
            {
                Logger.LogWarning("Ollama-Prozesse laufen nach Stop noch");
                return false;
            }

            Logger.LogInformation("Ollama gestoppt");
            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("Ollama Stop abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Ollama Stop fehlgeschlagen");
            return false;
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task<IReadOnlyList<string>> GetModelsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token);

            var probe = await HttpProbeHelper
                .GetAsync(_httpClient, TagsUrl, HttpProbeTimeout, linked.Token, TagsApiMaxBodyChars)
                .ConfigureAwait(false);

            if (!probe.IsSuccess)
            {
                Logger.LogWarning(
                    "Ollama /api/tags fehlgeschlagen: {Error} (HTTP {Code}), Body: {Body}",
                    probe.ErrorMessage,
                    probe.StatusCode,
                    HttpProbeHelper.TruncateForLog(probe.BodySnippet));
                return Array.Empty<string>();
            }

            return ParseModelNamesFromTagsBody(probe.BodySnippet);
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("Ollama GetModels abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Ollama GetModels fehlgeschlagen");
            return Array.Empty<string>();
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
                await DisposeServeHandleAsync().ConfigureAwait(false);
            }
            else
            {
                DetachServeHandleWithoutTermination();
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

    internal static string? ResolveOllamaExecutable()
    {
        foreach (var candidate in OllamaExecutableCandidates)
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

    private void DetachServeHandleWithoutTermination()
    {
        if (_serveHandle is null)
        {
            return;
        }

        Logger.LogInformation(
            "Ollama-Handle wird losgelöst (PID {Pid} läuft weiter)",
            _serveHandle.ProcessId);
        _serveHandle = null;
    }

    private async Task DisposeServeHandleAsync()
    {
        if (_serveHandle is null)
        {
            return;
        }

        try
        {
            await _serveHandle.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Ollama Serve-Handle Dispose fehlgeschlagen");
        }
        finally
        {
            _serveHandle = null;
        }
    }

    /// <summary>
    /// Minimaler Erreichbarkeits-Check fuer den Status-Polling-Loop.
    /// Reicht die stabile Wahrheit: HTTP 200 + Body enthaelt "models" → Running.
    /// Bewusst KEINE JSON-Deserialisierung — die ist hier Overkill und stoert
    /// nur, wenn Ollama mal leicht abweichende Bodies liefert.
    /// </summary>
    private async Task<OllamaApiProbeResult> ProbeTagsApiAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token);

            var probe = await HttpProbeHelper
                .GetAsync(_httpClient, TagsUrl, HttpProbeTimeout, linked.Token, StatusProbeMaxBodyChars)
                .ConfigureAwait(false);

            if (probe.IsTimeout)
            {
                Logger.LogDebug("Ollama /api/tags Timeout nach {Sec}s", HttpProbeTimeout.TotalSeconds);
                return OllamaApiProbeResult.Unreachable($"API Timeout ({HttpProbeTimeout.TotalSeconds:F0}s)");
            }

            if (probe.IsSuccess &&
                !string.IsNullOrEmpty(probe.BodySnippet) &&
                probe.BodySnippet.Contains("\"models\"", StringComparison.Ordinal))
            {
                Logger.LogDebug("Ollama /api/tags ok (HTTP {Code})", probe.StatusCode);
                return OllamaApiProbeResult.Reachable(
                    probe.StatusCode ?? 200,
                    "Ollama API erreichbar");
            }

            // Nicht-200 oder Body ohne "models" — beides ungesund. Wir loggen den Body
            // einmalig auf Info-Level, damit man bei Fehlersuche siehst was tatsaechlich kam.
            Logger.LogInformation(
                "Ollama /api/tags nicht ready (HTTP {Code}, Fehler: {Error}, Body: {Body})",
                probe.StatusCode,
                probe.ErrorMessage ?? "—",
                HttpProbeHelper.TruncateForLog(probe.BodySnippet, 200));

            var hint = probe.StatusCode.HasValue
                ? $"API HTTP {probe.StatusCode}"
                : probe.ErrorMessage ?? "API nicht erreichbar";
            return OllamaApiProbeResult.Unreachable(hint, probe.StatusCode);
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Ollama API-Probe fehlgeschlagen");
            return OllamaApiProbeResult.Unreachable("API nicht erreichbar");
        }
    }

    /// <summary>
    /// Echte JSON-Deserialisierung nur hier, weil GetModelsAsync die konkreten Modellnamen
    /// braucht. Der Status-Probe nutzt absichtlich KEINEN Parser — siehe ProbeTagsApiAsync.
    /// </summary>
    private static IReadOnlyList<string> ParseModelNamesFromTagsBody(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return Array.Empty<string>();
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("models", out var modelsElement) ||
                modelsElement.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<string>();
            }

            var names = new List<string>();
            foreach (var model in modelsElement.EnumerateArray())
            {
                if (model.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (model.TryGetProperty("name", out var nameElement))
                {
                    var name = nameElement.GetString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name);
                    }
                }
            }

            return names;
        }
        catch (JsonException ex)
        {
            Logger.LogWarning(ex, "Ollama Modelle aus /api/tags nicht lesbar");
            return Array.Empty<string>();
        }
    }

    private sealed class OllamaApiProbeResult
    {
        public bool IsReachable { get; init; }

        public int? HttpStatus { get; init; }

        public string StatusMessage { get; init; } = string.Empty;

        public string? UserHint { get; init; }

        public static OllamaApiProbeResult Reachable(int httpStatus, string statusMessage) =>
            new()
            {
                IsReachable = true,
                HttpStatus = httpStatus,
                StatusMessage = statusMessage,
            };

        public static OllamaApiProbeResult Unreachable(string userHint, int? httpStatus = null) =>
            new()
            {
                IsReachable = false,
                HttpStatus = httpStatus,
                UserHint = userHint,
                StatusMessage = userHint,
            };
    }
}
