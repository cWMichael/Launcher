using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using CyberWearLauncher.Resources;
using CyberWearLauncher.Services;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.ViewModels;

public sealed class MainViewModel : INotifyPropertyChanged
{
    private const int MaxLogEntries = 200;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan LogThrottleInterval = TimeSpan.FromSeconds(30);

    private static readonly ILogger Logger = LauncherLog.For<MainViewModel>();

    private readonly OllamaService _ollamaService = new();

    private readonly DockerService _dockerService = new();

    private readonly CyberFlowService _cyberFlowService;

    private readonly OpenWebUIService _openWebUiService;

    private readonly CyberCutProService _cyberCutProService = new();

    private readonly EchoService _echoService;

    private readonly Dispatcher _dispatcher;

    private readonly SemaphoreSlim _pollGate = new(1, 1);

    private readonly object _logLock = new();

    private readonly LogThrottle _logThrottle = new(LogThrottleInterval);

    private CancellationTokenSource? _pollingCts;

    private Task? _pollingTask;

    private int _globalOperationCount;

    private int _cyberFlowOperationCount;

    private int _openWebUiOperationCount;

    private int _cyberCutProOperationCount;

    private int _echoOperationCount;

    private bool _includeCyberCutProInStartAll;

    private string _gpuStatusText = "GPU: —";

    private string _ollamaStatusText = "Ollama: —";

    private string _dockerStatusText = "Docker: —";

    private string _cyberFlowStatusText = "cyberFlow: —";

    private string _openWebUiStatusText = "Open WebUI: —";

    private string _cyberCutProStatusText = "cyberCut-Pro: —";

    private string _echoStatusText = "ECHO: —";

    private string _marketingNotesStatusText = "Marketing Notizen: —";

    private string _marketingNotesPathLabel = MarketingNotesPaths.PreferredPath;

    private string _lastUpdatedText = "Letzte Aktualisierung: —";

    private string _busyStatusText = string.Empty;

    private Brush _gpuIndicatorBrush = StatusIndicatorBrushes.Unknown;

    private Brush _ollamaIndicatorBrush = StatusIndicatorBrushes.Stopped;

    private Brush _dockerIndicatorBrush = StatusIndicatorBrushes.Stopped;

    private Brush _cyberFlowIndicatorBrush = StatusIndicatorBrushes.Stopped;

    private Brush _openWebUiIndicatorBrush = StatusIndicatorBrushes.Stopped;

    private Brush _cyberCutProIndicatorBrush = StatusIndicatorBrushes.Stopped;

    private Brush _echoIndicatorBrush = StatusIndicatorBrushes.Stopped;

    private Brush _marketingNotesIndicatorBrush = StatusIndicatorBrushes.Stopped;

    private ServiceState _cyberFlowState = ServiceState.Stopped;

    private ServiceState _openWebUiState = ServiceState.Stopped;

    private ServiceState _cyberCutProState = ServiceState.Stopped;

    private ServiceState _echoState = ServiceState.Stopped;

    private bool _disposed;

    public MainViewModel()
    {
        _dispatcher = Application.Current?.Dispatcher
            ?? throw new InvalidOperationException("WPF Application.Dispatcher nicht verfügbar.");

        _cyberFlowService = new CyberFlowService(_ollamaService);
        _openWebUiService = new OpenWebUIService(_dockerService, _ollamaService);
        _echoService = new EchoService(_ollamaService);

        LogEntries = new ObservableCollection<LogEntry>();

        StartCyberFlowCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteCyberFlowStartAsync(ct).ConfigureAwait(true),
            _ => CanRunCyberFlowCommand());

        StopCyberFlowCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteCyberFlowStopAsync(ct).ConfigureAwait(true),
            _ => CanRunCyberFlowCommand());

        StartOpenWebUICommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteOpenWebUiStartAsync(ct).ConfigureAwait(true),
            _ => CanRunOpenWebUiCommand());

        StopOpenWebUICommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteOpenWebUiStopAsync(ct).ConfigureAwait(true),
            _ => CanRunOpenWebUiCommand());

        StartAllCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteStartAllAsync(ct).ConfigureAwait(true),
            _ => CanRunGlobalCommand());

        StopAllCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteStopAllAsync(ct).ConfigureAwait(true),
            _ => CanRunGlobalCommand());

        OpenCyberFlowBrowserCommand = new RelayCommand(
            _ => ExecuteOpenCyberFlowBrowser(),
            _ => CanOpenCyberFlowBrowser());

        OpenOpenWebUIBrowserCommand = new RelayCommand(
            _ => ExecuteOpenOpenWebUiBrowser(),
            _ => CanOpenOpenWebUiBrowser());

        StartCyberCutProCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteCyberCutProStartAsync(ct).ConfigureAwait(true),
            _ => CanRunCyberCutProCommand());

        StopCyberCutProCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteCyberCutProStopAsync(ct).ConfigureAwait(true),
            _ => CanRunCyberCutProCommand());

        OpenCyberCutProCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteCyberCutProOpenAsync(ct).ConfigureAwait(true),
            _ => CanRunCyberCutProCommand());

        OpenCyberCutProInputFolderCommand = new RelayCommand(
            _ => ExecuteOpenCyberCutProInputFolder(),
            _ => CanRunCyberCutProCommand());

        StartEchoCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteEchoStartAsync(ct).ConfigureAwait(true),
            _ => CanRunEchoCommand());

        StopEchoCommand = new AsyncRelayCommand(
            async (_, ct) => await ExecuteEchoStopAsync(ct).ConfigureAwait(true),
            _ => CanRunEchoCommand());

        OpenEchoBrowserCommand = new RelayCommand(
            _ => ExecuteOpenEchoBrowser(),
            _ => CanOpenEchoBrowser());

        OpenMarketingNotesCommand = new RelayCommand(
            _ => ExecuteOpenMarketingNotes(),
            _ => !_disposed && MarketingNotesPaths.ResolveExistingPath() is not null);

        RefreshMarketingNotesStatus();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event EventHandler? LogEntryAdded;

    public ObservableCollection<LogEntry> LogEntries { get; }

    public string ApplicationVersion { get; } =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "2.0.0";

    public string ApplicationVersionLabel { get; } =
        $"Launcher Version {Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "2.0.0"} · cyberCut-Pro";

    public string GpuStatusText
    {
        get => _gpuStatusText;
        private set => SetProperty(ref _gpuStatusText, value);
    }

    public string OllamaStatusText
    {
        get => _ollamaStatusText;
        private set => SetProperty(ref _ollamaStatusText, value);
    }

    public string DockerStatusText
    {
        get => _dockerStatusText;
        private set => SetProperty(ref _dockerStatusText, value);
    }

    public string CyberFlowStatusText
    {
        get => _cyberFlowStatusText;
        private set => SetProperty(ref _cyberFlowStatusText, value);
    }

    public string OpenWebUiStatusText
    {
        get => _openWebUiStatusText;
        private set => SetProperty(ref _openWebUiStatusText, value);
    }

    public string CyberFlowPortLabel { get; } = $"Port {CyberFlowService.Port}";

    public string OpenWebUiPortLabel { get; } = $"Port {OpenWebUIService.Port}";

    public string CyberCutProStatusText
    {
        get => _cyberCutProStatusText;
        private set => SetProperty(ref _cyberCutProStatusText, value);
    }

    public string CyberCutProDetailLabel { get; } = CyberCutProService.DetailLabel;

    public string EchoStatusText
    {
        get => _echoStatusText;
        private set => SetProperty(ref _echoStatusText, value);
    }

    public string EchoPortLabel { get; } = $"Port {EchoService.Port}";

    public Brush EchoIndicatorBrush
    {
        get => _echoIndicatorBrush;
        private set => SetProperty(ref _echoIndicatorBrush, value);
    }

    public string MarketingNotesStatusText
    {
        get => _marketingNotesStatusText;
        private set => SetProperty(ref _marketingNotesStatusText, value);
    }

    public string MarketingNotesPathLabel
    {
        get => _marketingNotesPathLabel;
        private set => SetProperty(ref _marketingNotesPathLabel, value);
    }

    public bool IncludeCyberCutProInStartAll
    {
        get => _includeCyberCutProInStartAll;
        set => SetProperty(ref _includeCyberCutProInStartAll, value);
    }

    public string LastUpdatedText
    {
        get => _lastUpdatedText;
        private set => SetProperty(ref _lastUpdatedText, value);
    }

    public string BusyStatusText
    {
        get => _busyStatusText;
        private set => SetProperty(ref _busyStatusText, value);
    }

    public Brush GpuIndicatorBrush
    {
        get => _gpuIndicatorBrush;
        private set => SetProperty(ref _gpuIndicatorBrush, value);
    }

    public Brush OllamaIndicatorBrush
    {
        get => _ollamaIndicatorBrush;
        private set => SetProperty(ref _ollamaIndicatorBrush, value);
    }

    public Brush DockerIndicatorBrush
    {
        get => _dockerIndicatorBrush;
        private set => SetProperty(ref _dockerIndicatorBrush, value);
    }

    public Brush CyberFlowIndicatorBrush
    {
        get => _cyberFlowIndicatorBrush;
        private set => SetProperty(ref _cyberFlowIndicatorBrush, value);
    }

    public Brush OpenWebUiIndicatorBrush
    {
        get => _openWebUiIndicatorBrush;
        private set => SetProperty(ref _openWebUiIndicatorBrush, value);
    }

    public Brush CyberCutProIndicatorBrush
    {
        get => _cyberCutProIndicatorBrush;
        private set => SetProperty(ref _cyberCutProIndicatorBrush, value);
    }

    public Brush MarketingNotesIndicatorBrush
    {
        get => _marketingNotesIndicatorBrush;
        private set => SetProperty(ref _marketingNotesIndicatorBrush, value);
    }

    public bool IsGlobalOperationInProgress => _globalOperationCount > 0;

    public bool IsCyberFlowOperationInProgress =>
        _cyberFlowOperationCount > 0 || _globalOperationCount > 0;

    public bool IsOpenWebUiOperationInProgress =>
        _openWebUiOperationCount > 0 || _globalOperationCount > 0;

    public bool IsCyberCutProOperationInProgress =>
        _cyberCutProOperationCount > 0 || _globalOperationCount > 0;

    public bool IsEchoOperationInProgress =>
        _echoOperationCount > 0 || _globalOperationCount > 0;

    public bool IsAnyOperationInProgress =>
        _globalOperationCount > 0 ||
        _cyberFlowOperationCount > 0 ||
        _openWebUiOperationCount > 0 ||
        _cyberCutProOperationCount > 0 ||
        _echoOperationCount > 0;

    public bool ShowBusyIndicator => IsAnyOperationInProgress;

    public ICommand StartCyberFlowCommand { get; }

    public ICommand StopCyberFlowCommand { get; }

    public ICommand StartOpenWebUICommand { get; }

    public ICommand StopOpenWebUICommand { get; }

    public ICommand StartAllCommand { get; }

    public ICommand StopAllCommand { get; }

    public ICommand OpenCyberFlowBrowserCommand { get; }

    public ICommand OpenOpenWebUIBrowserCommand { get; }

    public ICommand StartCyberCutProCommand { get; }

    public ICommand StopCyberCutProCommand { get; }

    public ICommand OpenCyberCutProCommand { get; }

    public ICommand OpenCyberCutProInputFolderCommand { get; }

    public ICommand StartEchoCommand { get; }

    public ICommand StopEchoCommand { get; }

    public ICommand OpenEchoBrowserCommand { get; }

    public ICommand OpenMarketingNotesCommand { get; }

    public void StartPolling()
    {
        ThrowIfDisposed();

        if (_pollingTask is { IsCompleted: false })
        {
            return;
        }

        _pollingCts?.Dispose();
        _pollingCts = new CancellationTokenSource();
        _pollingTask = RunPollingLoopAsync(_pollingCts.Token);

        AppendLog(LogSeverity.Info, "Status-Polling gestartet (kein automatischer Service-Start).");
    }

    public async Task<ActiveServicesInfo> GetActiveServicesAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        var ollama = await _ollamaService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var cyberFlow = await _cyberFlowService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var openWebUi = await _openWebUiService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var cyberCutPro = await _cyberCutProService.GetStatusAsync(cancellationToken).ConfigureAwait(false);
        var echo = await _echoService.GetStatusAsync(cancellationToken).ConfigureAwait(false);

        return new ActiveServicesInfo
        {
            OllamaActive = IsServiceActive(ollama.State),
            CyberFlowActive = IsServiceActive(cyberFlow.State),
            OpenWebUiActive = IsServiceActive(openWebUi.State),
            CyberCutProActive = IsServiceActive(cyberCutPro.State),
            EchoActive = IsServiceActive(echo.State),
        };
    }

    public async Task ShutdownAsync(
        ShutdownUserChoice choice,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await StopPollingAsync(cancellationToken).ConfigureAwait(false);

        if (choice == ShutdownUserChoice.StopServicesAndClose)
        {
            AppendLog(LogSeverity.Info, "Beende aktive Dienste vor dem Schließen…");
            try
            {
                await _echoService.StopAsync(cancellationToken).ConfigureAwait(false);
                await _openWebUiService.StopAsync(cancellationToken).ConfigureAwait(false);
                await _cyberFlowService.StopAsync(cancellationToken).ConfigureAwait(false);
                await _ollamaService.StopAsync(cancellationToken).ConfigureAwait(false);
                AppendLog(LogSeverity.Success, "Dienste wurden beendet.");
            }
            catch (OperationCanceledException)
            {
                AppendLog(LogSeverity.Warning, "Dienst-Stopp abgebrochen.");
                throw;
            }
            catch (Exception ex)
            {
                AppendLog(LogSeverity.Error, $"Fehler beim Beenden der Dienste: {ex.Message}");
            }
        }
        else if (choice == ShutdownUserChoice.LeaveServicesRunning)
        {
            AppendLog(LogSeverity.Info, "Launcher wird geschlossen — Dienste laufen weiter.");
        }

        var terminateHandles = choice == ShutdownUserChoice.StopServicesAndClose;

        await _echoService.DisposeAsync(terminateHandles).ConfigureAwait(false);
        await _openWebUiService.DisposeAsync(terminateHandles).ConfigureAwait(false);
        await _cyberFlowService.DisposeAsync(terminateHandles).ConfigureAwait(false);
        await _ollamaService.DisposeAsync(terminateHandles).ConfigureAwait(false);

        _disposed = true;
        _pollGate.Dispose();
    }

    private static bool IsServiceActive(ServiceState state) =>
        state is ServiceState.Running or ServiceState.Starting or ServiceState.Stopping;

    private async Task StopPollingAsync(CancellationToken cancellationToken = default)
    {
        if (_pollingCts is null)
        {
            return;
        }

        try
        {
            await _pollingCts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        if (_pollingTask is not null)
        {
            try
            {
                await _pollingTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Polling-Task Ende: {ex.Message}");
            }
        }

        _pollingCts.Dispose();
        _pollingCts = null;
        _pollingTask = null;
    }

    private async Task RunPollingLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && !_disposed)
        {
            if (await _pollGate.WaitAsync(0, cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await RefreshStatusAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Logger.LogWarning(ex, "Status-Polling Zyklus fehlgeschlagen");
                    AppendLogThrottled(
                        "polling-status-error",
                        LogSeverity.Warning,
                        "Status-Aktualisierung vorübergehend fehlgeschlagen.");
                }
                finally
                {
                    _pollGate.Release();
                }
            }

            try
            {
                await Task.Delay(PollInterval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task RefreshStatusAsync(CancellationToken cancellationToken)
    {
        var gpuTask = GPUDetector.GetGPUInfoAsync(cancellationToken: cancellationToken);
        var ollamaTask = _ollamaService.GetStatusAsync(cancellationToken);
        var dockerTask = _dockerService.GetStatusAsync(cancellationToken);
        var cyberFlowTask = _cyberFlowService.GetStatusAsync(cancellationToken);
        var openWebUiTask = _openWebUiService.GetStatusAsync(cancellationToken);
        var cyberCutProTask = _cyberCutProService.GetStatusAsync(cancellationToken);
        var echoTask = _echoService.GetStatusAsync(cancellationToken);

        await Task.WhenAll(gpuTask, ollamaTask, dockerTask, cyberFlowTask, openWebUiTask, cyberCutProTask, echoTask)
            .ConfigureAwait(false);

        var gpu = await gpuTask.ConfigureAwait(false);
        var ollama = await ollamaTask.ConfigureAwait(false);
        var docker = await dockerTask.ConfigureAwait(false);
        var cyberFlow = await cyberFlowTask.ConfigureAwait(false);
        var openWebUi = await openWebUiTask.ConfigureAwait(false);
        var cyberCutPro = await cyberCutProTask.ConfigureAwait(false);
        var echo = await echoTask.ConfigureAwait(false);

        await _dispatcher.InvokeAsync(
            () =>
            {
                ApplyGpuStatus(gpu);
                ApplyServiceStatus(ollama, "Ollama", s => OllamaStatusText = s, b => OllamaIndicatorBrush = b);
                ApplyServiceStatus(docker, "Docker", s => DockerStatusText = s, b => DockerIndicatorBrush = b);
                ApplyServiceStatus(cyberFlow, "cyberFlow", s => CyberFlowStatusText = s, b => CyberFlowIndicatorBrush = b);
                _cyberFlowState = cyberFlow.State;
                ApplyServiceStatus(openWebUi, "Open WebUI", s => OpenWebUiStatusText = s, b => OpenWebUiIndicatorBrush = b);
                _openWebUiState = openWebUi.State;
                ApplyServiceStatus(cyberCutPro, "cyberCut-Pro", s => CyberCutProStatusText = s, b => CyberCutProIndicatorBrush = b);
                _cyberCutProState = cyberCutPro.State;
                ApplyServiceStatus(echo, "ECHO", s => EchoStatusText = s, b => EchoIndicatorBrush = b);
                _echoState = echo.State;
                RefreshMarketingNotesStatus();
                LastUpdatedText = $"Letzte Aktualisierung: {DateTime.Now:HH:mm:ss}";
                RaiseAllCommandsCanExecuteChanged();
            },
            DispatcherPriority.DataBind).Task.ConfigureAwait(true);
    }

    private void RefreshMarketingNotesStatus()
    {
        var path = MarketingNotesPaths.ResolveExistingPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            MarketingNotesStatusText = "Marketing Notizen: Datei fehlt";
            MarketingNotesPathLabel =
                $"Erwartet: {MarketingNotesPaths.PreferredPath} oder Assets\\{MarketingNotesPaths.FileName} neben der EXE";
            MarketingNotesIndicatorBrush = StatusIndicatorBrushes.Error;
            return;
        }

        MarketingNotesStatusText = "Marketing Notizen: bereit (lokal, Browser)";
        MarketingNotesPathLabel = path;
        MarketingNotesIndicatorBrush = StatusIndicatorBrushes.Running;
    }

    private void ApplyGpuStatus(GPUInfo gpu)
    {
        if (gpu.IsDetected)
        {
            GpuStatusText = $"GPU: {gpu.Name} ({gpu.MemoryTotal})";
            GpuIndicatorBrush = StatusIndicatorBrushes.Running;
        }
        else
        {
            var hint = string.IsNullOrWhiteSpace(gpu.DetectionMessage)
                ? "nicht erkannt"
                : gpu.DetectionMessage;
            GpuStatusText = $"GPU: {hint}";
            GpuIndicatorBrush = StatusIndicatorBrushes.Error;
        }
    }

    private static void ApplyServiceStatus(
        ServiceStatus status,
        string label,
        Action<string> setText,
        Action<Brush> setBrush)
    {
        setText($"{label}: {status.Message}");
        setBrush(StatusIndicatorBrushes.ForState(status.State));
    }

    private async Task ExecuteCyberFlowStartAsync(CancellationToken cancellationToken)
    {
        EnterCyberFlowOperation("Starte cyberFlow…");
        try
        {
            var success = await _cyberFlowService.StartAsync(cancellationToken).ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Success, "cyberFlow gestartet.");
                _logThrottle.Reset("polling-status-error");
            }
            else
            {
                LogOperationFailure(
                    "cyberFlow.Start",
                    "cyberFlow Start fehlgeschlagen.",
                    "Prüfe Ollama, .venv, Port 8081 und backend/main.py.");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "cyberFlow Start abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"cyberFlow Start: {ex.Message}");
        }
        finally
        {
            LeaveCyberFlowOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteCyberFlowStopAsync(CancellationToken cancellationToken)
    {
        EnterCyberFlowOperation("Stoppe cyberFlow…");
        try
        {
            var success = await _cyberFlowService.StopAsync(cancellationToken).ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Success, "cyberFlow gestoppt.");
            }
            else
            {
                AppendLog(LogSeverity.Error, "cyberFlow Stop fehlgeschlagen.");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "cyberFlow Stop abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"cyberFlow Stop: {ex.Message}");
        }
        finally
        {
            LeaveCyberFlowOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteOpenWebUiStartAsync(CancellationToken cancellationToken)
    {
        EnterOpenWebUiOperation("Starte Open WebUI…");
        try
        {
            var success = await _openWebUiService.StartAsync(cancellationToken).ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Success, "Open WebUI gestartet.");
            }
            else
            {
                AppendLog(LogSeverity.Error, "Open WebUI Start fehlgeschlagen.");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "Open WebUI Start abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Open WebUI Start: {ex.Message}");
        }
        finally
        {
            LeaveOpenWebUiOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteOpenWebUiStopAsync(CancellationToken cancellationToken)
    {
        EnterOpenWebUiOperation("Stoppe Open WebUI…");
        try
        {
            var success = await _openWebUiService.StopAsync(cancellationToken).ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Success, "Open WebUI gestoppt.");
            }
            else
            {
                AppendLog(LogSeverity.Error, "Open WebUI Stop fehlgeschlagen.");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "Open WebUI Stop abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Open WebUI Stop: {ex.Message}");
        }
        finally
        {
            LeaveOpenWebUiOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteStartAllAsync(CancellationToken cancellationToken)
    {
        EnterGlobalOperation("Starte alle Komponenten…");
        try
        {
            var ollamaStatus = await _ollamaService.GetStatusAsync(cancellationToken).ConfigureAwait(true);
            if (ollamaStatus.State != ServiceState.Running)
            {
                AppendLog(LogSeverity.Info, "Starte Ollama…");
                if (!await _ollamaService.StartAsync(cancellationToken).ConfigureAwait(true))
                {
                    var ollamaAfterFail = await _ollamaService.GetStatusAsync(cancellationToken)
                        .ConfigureAwait(true);
                    AppendLog(
                        LogSeverity.Error,
                        $"Ollama: {ollamaAfterFail.Message} — Abbruch.");
                    return;
                }
            }

            if (!await _dockerService.IsEngineReadyAsync(cancellationToken).ConfigureAwait(true))
            {
                AppendLog(LogSeverity.Info, "Starte Docker Desktop (kann mehrere Minuten dauern)…");
                if (!await _dockerService.StartDockerDesktopAsync(cancellationToken).ConfigureAwait(true))
                {
                    AppendLog(LogSeverity.Error, "Docker Engine nicht bereit — Abbruch.");
                    return;
                }
            }

            AppendLog(LogSeverity.Info, "Starte cyberFlow…");
            if (!await _cyberFlowService.StartAsync(cancellationToken).ConfigureAwait(true))
            {
                AppendLog(LogSeverity.Error, "cyberFlow Start fehlgeschlagen — Abbruch.");
                return;
            }

            AppendLog(LogSeverity.Info, "Starte Open WebUI…");
            if (!await _openWebUiService.StartAsync(cancellationToken).ConfigureAwait(true))
            {
                AppendLog(LogSeverity.Error, "Open WebUI Start fehlgeschlagen.");
            }
            else
            {
                AppendLog(LogSeverity.Success, "Alle Komponenten gestartet.");
            }

            if (IncludeCyberCutProInStartAll)
            {
                AppendLog(LogSeverity.Info, "Starte cyberCut-Pro Control Center…");
                if (!await _cyberCutProService.StartControlCenterAsync(cancellationToken).ConfigureAwait(true))
                {
                    AppendLog(LogSeverity.Warning, "cyberCut-Pro Control Center konnte nicht gestartet werden.");
                }
                else
                {
                    AppendLog(LogSeverity.Success, "cyberCut-Pro Control Center gestartet.");
                }
            }

            AppendLog(LogSeverity.Info, "Starte ECHO…");
            if (!await _echoService.StartAsync(cancellationToken).ConfigureAwait(true))
            {
                AppendLog(LogSeverity.Warning, "ECHO Start fehlgeschlagen — andere Dienste laufen weiter.");
            }
            else
            {
                AppendLog(LogSeverity.Success, "ECHO gestartet.");
                try { _echoService.OpenInBrowser(); } catch { /* Browser-Fehler nicht kritisch */ }
            }

            await OpenBrowsersWhenHealthyAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "Start All abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Start All: {ex.Message}");
        }
        finally
        {
            LeaveGlobalOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task OpenBrowsersWhenHealthyAsync(CancellationToken cancellationToken)
    {
        AppendLog(LogSeverity.Info, "Warte auf cyberFlow (max. 60s)…");
        var flowReady = await HttpWaitHelper.WaitForSuccessAsync(
                InternalUrls.FlowHealthLocal,
                InternalUrls.BrowserWaitTimeout,
                InternalUrls.BrowserPollInterval,
                cancellationToken)
            .ConfigureAwait(true);

        if (!flowReady)
        {
            var probeLogin = await HttpWaitHelper.WaitForSuccessAsync(
                    InternalUrls.FlowLoginProbeLocal,
                    TimeSpan.FromSeconds(15),
                    InternalUrls.BrowserPollInterval,
                    cancellationToken)
                .ConfigureAwait(true);
            flowReady = probeLogin;
        }

        if (flowReady)
        {
            AppendLog(LogSeverity.Info, "cyberFlow erreichbar — öffne Browser.");
            ExecuteOpenCyberFlowBrowser();
        }
        else
        {
            AppendLog(LogSeverity.Warning, "cyberFlow nach Timeout nicht erreichbar — Browser nicht geöffnet.");
        }

        var openWebUi = await _openWebUiService.GetStatusAsync(cancellationToken).ConfigureAwait(true);
        if (openWebUi.State is not (ServiceState.Running or ServiceState.Starting))
        {
            return;
        }

        AppendLog(LogSeverity.Info, "Warte auf cyberKI Chat (max. 60s)…");
        var kiReady = await HttpWaitHelper.WaitForSuccessAsync(
                InternalUrls.CyberKiHealthLocal,
                InternalUrls.BrowserWaitTimeout,
                InternalUrls.BrowserPollInterval,
                cancellationToken)
            .ConfigureAwait(true);

        if (kiReady)
        {
            AppendLog(LogSeverity.Info, "cyberKI Chat erreichbar — öffne Browser.");
            ExecuteOpenOpenWebUiBrowser();
        }
        else
        {
            AppendLog(LogSeverity.Warning, "cyberKI Chat nach Timeout nicht erreichbar — Browser nicht geöffnet.");
        }
    }

    private async Task ExecuteStopAllAsync(CancellationToken cancellationToken)
    {
        EnterGlobalOperation("Stoppe alle Komponenten…");
        try
        {
            AppendLog(LogSeverity.Info, "Stoppe ECHO…");
            await _echoService.StopAsync(cancellationToken).ConfigureAwait(true);

            AppendLog(LogSeverity.Info, "Stoppe Open WebUI…");
            await _openWebUiService.StopAsync(cancellationToken).ConfigureAwait(true);

            AppendLog(LogSeverity.Info, "Stoppe cyberFlow…");
            await _cyberFlowService.StopAsync(cancellationToken).ConfigureAwait(true);

            AppendLog(LogSeverity.Info, "Stoppe Ollama…");
            await _ollamaService.StopAsync(cancellationToken).ConfigureAwait(true);

            AppendLog(LogSeverity.Success, "Stop-Sequenz abgeschlossen (Docker Desktop bleibt aktiv).");
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "Stop All abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Stop All: {ex.Message}");
        }
        finally
        {
            LeaveGlobalOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private void ExecuteOpenCyberFlowBrowser()
    {
        try
        {
            _cyberFlowService.OpenInBrowser();
            AppendLog(LogSeverity.Info, "Browser: cyberFlow geöffnet.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Browser cyberFlow: {ex.Message}");
        }
    }

    private void ExecuteOpenOpenWebUiBrowser()
    {
        try
        {
            _openWebUiService.OpenInBrowser();
            AppendLog(LogSeverity.Info, "Browser: Open WebUI geöffnet.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Browser Open WebUI: {ex.Message}");
        }
    }

    private async Task ExecuteCyberCutProStartAsync(CancellationToken cancellationToken)
    {
        EnterCyberCutProOperation("Starte cyberCut-Pro…");
        try
        {
            var success = await _cyberCutProService.StartControlCenterAsync(cancellationToken)
                .ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Success, "cyberCut-Pro Control Center gestartet.");
            }
            else
            {
                LogOperationFailure(
                    "cyberCutPro.Start",
                    "cyberCut-Pro Start fehlgeschlagen.",
                    CyberCutProPaths.InstallRoot);
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "cyberCut-Pro Start abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"cyberCut-Pro Start: {ex.Message}");
        }
        finally
        {
            LeaveCyberCutProOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteCyberCutProStopAsync(CancellationToken cancellationToken)
    {
        EnterCyberCutProOperation("Stoppe cyberCut-Pro Control Center…");
        try
        {
            var success = await _cyberCutProService.StopControlCenterAsync(cancellationToken)
                .ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Success, "cyberCut-Pro Control Center gestoppt (Watcher bleibt unberührt).");
            }
            else
            {
                AppendLog(LogSeverity.Error, "cyberCut-Pro Stop fehlgeschlagen.");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "cyberCut-Pro Stop abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"cyberCut-Pro Stop: {ex.Message}");
        }
        finally
        {
            LeaveCyberCutProOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteCyberCutProOpenAsync(CancellationToken cancellationToken)
    {
        EnterCyberCutProOperation("Öffne cyberCut-Pro…");
        try
        {
            var success = await _cyberCutProService.OpenControlCenterAsync(cancellationToken)
                .ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Info, "cyberCut-Pro Control Center aktiv.");
            }
            else
            {
                AppendLog(LogSeverity.Error, "cyberCut-Pro konnte nicht geöffnet werden.");
            }
        }
        catch (OperationCanceledException)
        {
            AppendLog(LogSeverity.Warning, "cyberCut-Pro Öffnen abgebrochen.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"cyberCut-Pro Öffnen: {ex.Message}");
        }
        finally
        {
            LeaveCyberCutProOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteEchoStartAsync(CancellationToken cancellationToken)
    {
        EnterEchoOperation("Starte ECHO…");
        try
        {
            var success = await _echoService.StartAsync(cancellationToken).ConfigureAwait(true);
            if (success)
            {
                AppendLog(LogSeverity.Success, "ECHO gestartet.");
                _echoService.OpenInBrowser();
            }
            else
            {
                LogOperationFailure("echo.Start", "ECHO Start fehlgeschlagen.", EchoService.PythonWExe);
            }
        }
        catch (OperationCanceledException) { AppendLog(LogSeverity.Warning, "ECHO Start abgebrochen."); }
        catch (Exception ex)              { AppendLog(LogSeverity.Error, $"ECHO Start: {ex.Message}"); }
        finally
        {
            LeaveEchoOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private async Task ExecuteEchoStopAsync(CancellationToken cancellationToken)
    {
        EnterEchoOperation("Stoppe ECHO…");
        try
        {
            var success = await _echoService.StopAsync(cancellationToken).ConfigureAwait(true);
            AppendLog(success ? LogSeverity.Success : LogSeverity.Error,
                success ? "ECHO gestoppt." : "ECHO Stop fehlgeschlagen.");
        }
        catch (OperationCanceledException) { AppendLog(LogSeverity.Warning, "ECHO Stop abgebrochen."); }
        catch (Exception ex)              { AppendLog(LogSeverity.Error, $"ECHO Stop: {ex.Message}"); }
        finally
        {
            LeaveEchoOperation();
            await TriggerStatusRefreshAsync(cancellationToken).ConfigureAwait(true);
        }
    }

    private void ExecuteOpenEchoBrowser()
    {
        try   { _echoService.OpenInBrowser(); AppendLog(LogSeverity.Info, "Browser: ECHO geöffnet."); }
        catch (Exception ex) { AppendLog(LogSeverity.Error, $"Browser ECHO: {ex.Message}"); }
    }

    private void EnterEchoOperation(string busyText)
    {
        Interlocked.Increment(ref _echoOperationCount);
        BusyStatusText = busyText;
        NotifyOperationStateChanged();
    }

    private void LeaveEchoOperation()
    {
        Interlocked.Decrement(ref _echoOperationCount);
        if (_echoOperationCount < 0) Interlocked.Exchange(ref _echoOperationCount, 0);
        BusyStatusText = IsAnyOperationInProgress ? BusyStatusText : string.Empty;
        NotifyOperationStateChanged();
    }

    private void ExecuteOpenCyberCutProInputFolder()
    {
        try
        {
            _cyberCutProService.OpenInputFolder();
            AppendLog(LogSeverity.Info, "Ordner Artikel\\Eingang geöffnet.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Eingangsordner: {ex.Message}");
        }
    }

    private void ExecuteOpenMarketingNotes()
    {
        var path = MarketingNotesPaths.ResolveExistingPath();
        if (string.IsNullOrWhiteSpace(path))
        {
            AppendLog(
                LogSeverity.Warning,
                "Marketing-Notizen: Datei fehlt. Erwartet: C:\\Projects\\Marketing Notizen\\marketing-notizen.html "
                + "oder Assets\\marketing-notizen.html neben der Launcher-EXE.");
            return;
        }

        try
        {
            Logger.LogInformation("Öffne Marketing-Notizen: {Path}", path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true,
            });
            AppendLog(LogSeverity.Info, "Marketing-Notizen im Browser geöffnet.");
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Error, $"Marketing-Notizen: {ex.Message}");
        }
    }

    private async Task TriggerStatusRefreshAsync(CancellationToken cancellationToken)
    {
        if (!await _pollGate.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(true))
        {
            return;
        }

        try
        {
            await RefreshStatusAsync(cancellationToken).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppendLog(LogSeverity.Warning, $"Sofort-Aktualisierung: {ex.Message}");
        }
        finally
        {
            _pollGate.Release();
        }
    }

    private bool CanRunCyberFlowCommand() => !_disposed && !IsCyberFlowOperationInProgress;

    private bool CanRunOpenWebUiCommand() => !_disposed && !IsOpenWebUiOperationInProgress;

    private bool CanRunCyberCutProCommand() => !_disposed && !IsCyberCutProOperationInProgress;

    private bool CanRunEchoCommand() => !_disposed && !IsEchoOperationInProgress;

    private bool CanRunGlobalCommand() => !_disposed && !IsAnyOperationInProgress;

    private bool CanOpenCyberFlowBrowser() =>
        !_disposed &&
        !IsCyberFlowOperationInProgress &&
        _cyberFlowState == ServiceState.Running;

    private bool CanOpenOpenWebUiBrowser() =>
        !_disposed &&
        !IsOpenWebUiOperationInProgress &&
        _openWebUiState == ServiceState.Running;

    private bool CanOpenEchoBrowser() =>
        !_disposed &&
        !IsEchoOperationInProgress &&
        _echoState == ServiceState.Running;

    private void EnterGlobalOperation(string busyText)
    {
        Interlocked.Increment(ref _globalOperationCount);
        BusyStatusText = busyText;
        NotifyOperationStateChanged();
    }

    private void LeaveGlobalOperation()
    {
        Interlocked.Decrement(ref _globalOperationCount);
        if (_globalOperationCount < 0)
        {
            Interlocked.Exchange(ref _globalOperationCount, 0);
        }

        BusyStatusText = IsAnyOperationInProgress ? BusyStatusText : string.Empty;
        NotifyOperationStateChanged();
    }

    private void EnterCyberFlowOperation(string busyText)
    {
        Interlocked.Increment(ref _cyberFlowOperationCount);
        BusyStatusText = busyText;
        NotifyOperationStateChanged();
    }

    private void LeaveCyberFlowOperation()
    {
        Interlocked.Decrement(ref _cyberFlowOperationCount);
        if (_cyberFlowOperationCount < 0)
        {
            Interlocked.Exchange(ref _cyberFlowOperationCount, 0);
        }

        BusyStatusText = IsAnyOperationInProgress ? BusyStatusText : string.Empty;
        NotifyOperationStateChanged();
    }

    private void EnterOpenWebUiOperation(string busyText)
    {
        Interlocked.Increment(ref _openWebUiOperationCount);
        BusyStatusText = busyText;
        NotifyOperationStateChanged();
    }

    private void LeaveOpenWebUiOperation()
    {
        Interlocked.Decrement(ref _openWebUiOperationCount);
        if (_openWebUiOperationCount < 0)
        {
            Interlocked.Exchange(ref _openWebUiOperationCount, 0);
        }

        BusyStatusText = IsAnyOperationInProgress ? BusyStatusText : string.Empty;
        NotifyOperationStateChanged();
    }

    private void EnterCyberCutProOperation(string busyText)
    {
        Interlocked.Increment(ref _cyberCutProOperationCount);
        BusyStatusText = busyText;
        NotifyOperationStateChanged();
    }

    private void LeaveCyberCutProOperation()
    {
        Interlocked.Decrement(ref _cyberCutProOperationCount);
        if (_cyberCutProOperationCount < 0)
        {
            Interlocked.Exchange(ref _cyberCutProOperationCount, 0);
        }

        BusyStatusText = IsAnyOperationInProgress ? BusyStatusText : string.Empty;
        NotifyOperationStateChanged();
    }

    private void NotifyOperationStateChanged()
    {
        RaisePropertyChanged(nameof(IsGlobalOperationInProgress));
        RaisePropertyChanged(nameof(IsCyberFlowOperationInProgress));
        RaisePropertyChanged(nameof(IsOpenWebUiOperationInProgress));
        RaisePropertyChanged(nameof(IsCyberCutProOperationInProgress));
        RaisePropertyChanged(nameof(IsEchoOperationInProgress));
        RaisePropertyChanged(nameof(IsAnyOperationInProgress));
        RaisePropertyChanged(nameof(ShowBusyIndicator));
        RaisePropertyChanged(nameof(BusyStatusText));
        RaiseAllCommandsCanExecuteChanged();
    }

    private void RaiseAllCommandsCanExecuteChanged()
    {
        (StartCyberFlowCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StopCyberFlowCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StartOpenWebUICommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StopOpenWebUICommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StartAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StopAllCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenCyberFlowBrowserCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (OpenOpenWebUIBrowserCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (StartCyberCutProCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StopCyberCutProCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenCyberCutProCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenCyberCutProInputFolderCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (StartEchoCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (StopEchoCommand as AsyncRelayCommand)?.RaiseCanExecuteChanged();
        (OpenEchoBrowserCommand as RelayCommand)?.RaiseCanExecuteChanged();
        (OpenMarketingNotesCommand as RelayCommand)?.RaiseCanExecuteChanged();
    }

    private void AppendLog(LogSeverity severity, string message)
    {
        var entry = new LogEntry(DateTime.Now, severity, message);

        void AddOnUi()
        {
            lock (_logLock)
            {
                LogEntries.Add(entry);
                while (LogEntries.Count > MaxLogEntries)
                {
                    LogEntries.RemoveAt(0);
                }
            }

            LogEntryAdded?.Invoke(this, EventArgs.Empty);
        }

        if (_dispatcher.CheckAccess())
        {
            AddOnUi();
            return;
        }

        _dispatcher.BeginInvoke(AddOnUi, DispatcherPriority.DataBind);
    }

    private void AppendLogThrottled(string key, LogSeverity severity, string message)
    {
        if (!_logThrottle.ShouldLog(key))
        {
            return;
        }

        AppendLog(severity, message);
    }

    private void LogOperationFailure(string operation, string userMessage, string? technicalDetail = null)
    {
        AppendLog(LogSeverity.Error, userMessage);
        if (!string.IsNullOrWhiteSpace(technicalDetail))
        {
            Logger.LogError("{Operation}: {Detail}", operation, technicalDetail);
        }
        else
        {
            Logger.LogError("{Operation} fehlgeschlagen", operation);
        }
    }

    private void SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }

        field = value;
        RaisePropertyChanged(propertyName);
    }

    private void RaisePropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(MainViewModel));
        }
    }
}
