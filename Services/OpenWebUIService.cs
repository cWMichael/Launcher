using System.Diagnostics;
using System.Net.Http;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Services;

public sealed class OpenWebUIService : IAsyncDisposable
{
    public const string ProjectPath = @"C:\Projects\cy-Lokale-KI";

    public const int Port = InternalUrls.CyberKiPort;

    public static string WebUrl => InternalUrls.CyberKiWeb;

    private static string HealthProbeUrl => InternalUrls.CyberKiHealthLocal;

    private static readonly TimeSpan HttpProbeTimeout = TimeSpan.FromSeconds(10);

    private static readonly TimeSpan ComposeCommandTimeout = TimeSpan.FromMinutes(3);

    private static readonly TimeSpan ComposeDownTimeout = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan StartReadyTimeout = TimeSpan.FromSeconds(60);

    private static readonly TimeSpan StopPortFreeTimeout = TimeSpan.FromSeconds(30);

    private static readonly ILogger Logger = LauncherLog.For<OpenWebUIService>();

    private readonly DockerService _dockerService;

    private readonly OllamaService _ollamaService;

    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);

    private readonly HttpClient _httpClient;

    private readonly CancellationTokenSource _disposeCts = new();

    public OpenWebUIService(DockerService? dockerService = null, OllamaService? ollamaService = null)
    {
        _dockerService = dockerService ?? new DockerService();
        _ollamaService = ollamaService ?? new OllamaService();
        _httpClient = new HttpClient
        {
            Timeout = HttpProbeTimeout,
        };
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
                Logger.LogDebug("Open WebUI Dispose: Launcher-Ressourcen freigegeben");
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

    public async Task<ServiceStatus> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var portActive = PortChecker.IsPortInUse(Port);
            var httpReachable = await IsWebUiReachableAsync(cancellationToken).ConfigureAwait(false);

            if (httpReachable)
            {
                return ServiceStatus.Create(ServiceState.Running, "Open WebUI erreichbar");
            }

            if (portActive && !httpReachable)
            {
                var portConflict = !await AreComposeServicesRunningAsync(cancellationToken).ConfigureAwait(false);
                if (portConflict)
                {
                    return ServiceStatus.Create(ServiceState.Error, "Port 3000 belegt (fremder Prozess?)");
                }

                return ServiceStatus.Create(
                    ServiceState.Starting,
                    "Port 3000 aktiv, HTTP noch nicht bereit");
            }

            var composeRunning = await AreComposeServicesRunningAsync(cancellationToken).ConfigureAwait(false);
            if (composeRunning)
            {
                return ServiceStatus.Create(ServiceState.Starting, "Container laufen, UI noch nicht erreichbar");
            }

            return ServiceStatus.Create(ServiceState.Stopped, "Open WebUI gestoppt");
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("Open WebUI GetStatus abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Open WebUI GetStatus fehlgeschlagen");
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
                Logger.LogInformation("Open WebUI läuft bereits");
                return true;
            }

            if (!await EnsureDockerReadyAsync(cancellationToken).ConfigureAwait(false))
            {
                Logger.LogError("Docker-Voraussetzung für Open WebUI nicht erfüllt");
                return false;
            }

            if (PortChecker.IsPortInUse(Port) &&
                (await GetStatusAsync(cancellationToken).ConfigureAwait(false)).State != ServiceState.Running)
            {
                Logger.LogError("Port {Port} ist belegt, Open WebUI kann nicht starten", Port);
                return false;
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
                Logger.LogError("Open WebUI-Projektordner fehlt: {Path}", ProjectPath);
                return false;
            }

            var composeFile = Path.Combine(ProjectPath, "docker-compose.yml");
            var composeYaml = Path.Combine(ProjectPath, "compose.yaml");
            if (!File.Exists(composeFile) && !File.Exists(composeYaml))
            {
                Logger.LogError(
                    "docker-compose.yml/compose.yaml nicht gefunden in {Path}",
                    ProjectPath);
                return false;
            }

            var dockerExe = DockerService.ResolveDockerExecutable();
            if (dockerExe is null)
            {
                Logger.LogError("docker.exe nicht gefunden");
                return false;
            }

            Logger.LogInformation("Starte Open WebUI: docker compose up -d");
            CommandResult upResult;
            try
            {
                upResult = await ProcessHelper.RunCommandCaptureAsync(
                        dockerExe,
                        "compose up -d",
                        ComposeCommandTimeout,
                        cancellationToken,
                        ProjectPath)
                    .ConfigureAwait(false);
            }
            catch (TimeoutException ex)
            {
                Logger.LogError(ex, "docker compose up Timeout nach {Minutes} Min", ComposeCommandTimeout.TotalMinutes);
                return false;
            }

            if (upResult.ExitCode != 0)
            {
                Logger.LogError(
                    "docker compose up fehlgeschlagen (Exit {Code}): {Error}",
                    upResult.ExitCode,
                    upResult.StandardError.Trim());
                return false;
            }

            var portReady = await PortChecker.WaitForPortListeningAsync(
                    Port,
                    StartReadyTimeout,
                    cancellationToken,
                    TimeSpan.FromSeconds(1))
                .ConfigureAwait(false);

            if (!portReady)
            {
                Logger.LogError("Open WebUI-Port {Port} nicht rechtzeitig bereit", Port);
                return false;
            }

            if (!await IsWebUiReachableAsync(cancellationToken).ConfigureAwait(false))
            {
                Logger.LogError("Open WebUI HTTP nicht erreichbar nach Start");
                return false;
            }

            Logger.LogInformation("Open WebUI gestartet");
            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("Open WebUI Start abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Open WebUI Start fehlgeschlagen");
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
            Logger.LogInformation("Stoppe Open WebUI");

            if (!Directory.Exists(ProjectPath))
            {
                Logger.LogWarning("Projektordner fehlt, versuche Port-Freigabe: {Path}", ProjectPath);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
                return await PortChecker.WaitForPortFreeAsync(
                        Port,
                        StopPortFreeTimeout,
                        cancellationToken,
                        TimeSpan.FromSeconds(1))
                    .ConfigureAwait(false);
            }

            var dockerExe = DockerService.ResolveDockerExecutable();
            if (dockerExe is null)
            {
                Logger.LogError("docker.exe nicht gefunden");
                return false;
            }

            var downResult = await ProcessHelper.RunCommandCaptureAsync(
                    dockerExe,
                    "compose down",
                    ComposeDownTimeout,
                    cancellationToken,
                    ProjectPath)
                .ConfigureAwait(false);

            if (downResult.ExitCode != 0)
            {
                Logger.LogError(
                    "docker compose down fehlgeschlagen (Exit {Code}): {Error}",
                    downResult.ExitCode,
                    downResult.StandardError.Trim());
                return false;
            }

            var portFree = await PortChecker.WaitForPortFreeAsync(
                    Port,
                    StopPortFreeTimeout,
                    cancellationToken,
                    TimeSpan.FromSeconds(1))
                .ConfigureAwait(false);

            if (!portFree)
            {
                Logger.LogWarning("Port {Port} nach compose down noch belegt", Port);
                await ProcessHelper.KillProcessByPortAsync(Port, cancellationToken).ConfigureAwait(false);
                portFree = await PortChecker.WaitForPortFreeAsync(
                        Port,
                        StopPortFreeTimeout,
                        cancellationToken,
                        TimeSpan.FromSeconds(1))
                    .ConfigureAwait(false);
            }

            if (await AreComposeServicesRunningAsync(cancellationToken).ConfigureAwait(false))
            {
                Logger.LogWarning("Open WebUI-Container laufen nach compose down noch");
                return false;
            }

            if (!portFree)
            {
                return false;
            }

            Logger.LogInformation("Open WebUI gestoppt");
            return true;
        }
        catch (OperationCanceledException)
        {
            Logger.LogWarning("Open WebUI Stop abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Open WebUI Stop fehlgeschlagen");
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
            Logger.LogInformation("Öffne Open WebUI im Browser: {Url}", WebUrl);
            Process.Start(new ProcessStartInfo
            {
                FileName = WebUrl,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Browser konnte nicht geöffnet werden: {Url}", WebUrl);
            throw;
        }
    }

    private async Task<bool> EnsureDockerReadyAsync(CancellationToken cancellationToken)
    {
        if (await _dockerService.IsEngineReadyAsync(cancellationToken).ConfigureAwait(false))
        {
            return true;
        }

        Logger.LogInformation("Docker Engine nicht bereit — starte Docker Desktop");
        return await _dockerService.StartDockerDesktopAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool> IsWebUiReachableAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken,
                _disposeCts.Token);
            using var request = new HttpRequestMessage(HttpMethod.Get, HealthProbeUrl);
            using var response = await _httpClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    linked.Token)
                .ConfigureAwait(false);

            var code = (int)response.StatusCode;
            var success = code is >= 200 and < 400;
            if (!success)
            {
                Logger.LogDebug("Open WebUI HTTP {Status}", code);
            }

            return success;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning("Open WebUI HTTP Timeout ({Seconds}s)", HttpProbeTimeout.TotalSeconds);
            return false;
        }
        catch (OperationCanceledException) when (_disposeCts.IsCancellationRequested || cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Open WebUI HTTP-Check fehlgeschlagen");
            return false;
        }
    }

    private async Task<bool> AreComposeServicesRunningAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(ProjectPath))
        {
            return false;
        }

        var dockerExe = DockerService.ResolveDockerExecutable();
        if (dockerExe is null)
        {
            return false;
        }

        try
        {
            var result = await ProcessHelper.RunCommandCaptureAsync(
                    dockerExe,
                    "compose ps --status running -q",
                    TimeSpan.FromSeconds(30),
                    cancellationToken,
                    ProjectPath)
                .ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                Logger.LogDebug(
                    "docker compose ps Exit {Code}: {Error}",
                    result.ExitCode,
                    result.StandardError.Trim());
                return false;
            }

            return !string.IsNullOrWhiteSpace(result.StandardOutput);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "docker compose ps fehlgeschlagen");
            return false;
        }
    }
}
