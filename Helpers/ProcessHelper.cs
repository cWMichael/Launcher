using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using CyberWearLauncher.Logging;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Helpers;

public static class ProcessHelper
{
    private static readonly ILogger Logger = LauncherLog.For(typeof(ProcessHelper));

    // Windows DE: ABHÖREN, EN: LISTENING
    private static readonly Regex ListeningStatePidRegex = new(
        @"\s+(?:LISTENING|ABH[ÖO]?REN)\s+(\d+)\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    public static bool IsProcessRunning(string processName)
    {
        if (string.IsNullOrWhiteSpace(processName))
        {
            throw new ArgumentException("Prozessname darf nicht leer sein.", nameof(processName));
        }

        var normalized = processName.Trim();
        if (normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            normalized = normalized[..^4];
        }

        var processes = Process.GetProcessesByName(normalized);
        try
        {
            var running = processes.Length > 0;
            Logger.LogDebug(
                "IsProcessRunning({Name}) = {Running} ({Count} Instanz/en)",
                processName,
                running,
                processes.Length);
            return running;
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    public static async Task<HiddenProcessHandle> StartHiddenAsync(
        string fileName,
        string arguments,
        string? workingDirectory = null,
        CancellationToken cancellationToken = default,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Dateiname darf nicht leer sein.", nameof(fileName));
        }

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments ?? string.Empty,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? Environment.CurrentDirectory
                : workingDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                psi.Environment[pair.Key] = pair.Value;
            }
        }

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true,
        };

        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException($"Prozess konnte nicht gestartet werden: {fileName}");
            }

            Logger.LogInformation(
                "Prozess gestartet: {FileName} {Arguments} (PID {Pid}, CWD {Cwd})",
                fileName,
                arguments,
                process.Id,
                psi.WorkingDirectory);

            _ = PumpOutputAsync(process.StandardOutput, LogLevel.Information, "stdout", process.Id, cancellationToken);
            _ = PumpOutputAsync(process.StandardError, LogLevel.Warning, "stderr", process.Id, cancellationToken);

            return new HiddenProcessHandle(process);
        }
        catch
        {
            process.Dispose();
            throw;
        }
    }

    public static async Task<bool> KillProcessTreeAsync(
        int processId,
        CancellationToken cancellationToken = default)
    {
        if (processId <= 0)
        {
            Logger.LogWarning("KillProcessTree: ungültige PID {Pid}", processId);
            return false;
        }

        Process? process = null;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            Logger.LogDebug("KillProcessTree: PID {Pid} existiert nicht", processId);
            return true;
        }

        using (process)
        {
            try
            {
                if (process.HasExited)
                {
                    Logger.LogDebug("KillProcessTree: PID {Pid} bereits beendet", processId);
                    return true;
                }

                Logger.LogInformation(
                    "Beende Prozessbaum PID {Pid} ({Name})",
                    processId,
                    process.ProcessName);

                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                Logger.LogError(ex, "KillProcessTree fehlgeschlagen für PID {Pid}", processId);
                return false;
            }
        }
    }

    public static async Task<bool> KillProcessByPortAsync(
        int port,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);

        var processIds = await GetProcessIdsByListeningPortAsync(port, cancellationToken)
            .ConfigureAwait(false);

        if (processIds.Count == 0)
        {
            Logger.LogInformation("KillProcessByPort: kein Listener auf Port {Port}", port);
            return true;
        }

        var success = true;
        foreach (var processId in processIds)
        {
            var killed = await KillProcessTreeAsync(processId, cancellationToken).ConfigureAwait(false);
            if (!killed)
            {
                success = false;
            }
        }

        return success;
    }

    public static async Task<IReadOnlyList<int>> GetProcessIdsByListeningPortAsync(
        int port,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);

        if (!OperatingSystem.IsWindows())
        {
            Logger.LogWarning("Port-zu-PID-Auflösung wird nur unter Windows unterstützt");
            return Array.Empty<int>();
        }

        CommandResult result;
        try
        {
            result = await RunCommandCaptureAsync(
                    "netstat.exe",
                    "-ano -p tcp",
                    TimeSpan.FromSeconds(20),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "netstat für Port {Port} fehlgeschlagen", port);
            return Array.Empty<int>();
        }

        if (result.ExitCode != 0)
        {
            Logger.LogWarning(
                "netstat ExitCode {Code}: {Error}",
                result.ExitCode,
                result.StandardError);
            return Array.Empty<int>();
        }

        return ParseNetstatListeningProcessIds(result.StandardOutput, port);
    }

    public static async Task<CommandResult> RunCommandCaptureAsync(
        string fileName,
        string arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        string? workingDirectory = null,
        IReadOnlyDictionary<string, string>? environment = null)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            throw new ArgumentException("Dateiname darf nicht leer sein.", nameof(fileName));
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            Arguments = arguments ?? string.Empty,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            psi.WorkingDirectory = workingDirectory;
        }

        if (environment is not null)
        {
            foreach (var pair in environment)
            {
                psi.Environment[pair.Key] = pair.Value;
            }
        }

        using var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true,
        };

        if (!process.Start())
        {
            throw new InvalidOperationException($"Befehl konnte nicht gestartet werden: {fileName}");
        }

        Logger.LogDebug(
            "Befehl gestartet: {File} {Args} (PID {Pid}, CWD {Cwd})",
            fileName,
            arguments,
            process.Id,
            psi.WorkingDirectory ?? Environment.CurrentDirectory);

        var stdoutTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        var stderrTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning("Befehl-Timeout: {File} {Args}", fileName, arguments);
            await TryTerminateProcessAsync(process).ConfigureAwait(false);
            throw new TimeoutException($"Timeout nach {timeout.TotalSeconds:F0}s: {fileName} {arguments}");
        }
        catch (OperationCanceledException)
        {
            await TryTerminateProcessAsync(process).ConfigureAwait(false);
            throw;
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        Logger.LogDebug("Befehl beendet: {File} ExitCode {Code}", fileName, process.ExitCode);

        return new CommandResult(process.ExitCode, stdout, stderr);
    }

    private static async Task TryTerminateProcessAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Prozessabbruch nach Timeout fehlgeschlagen (PID {Pid})", process.Id);
        }
    }

    private static IReadOnlyList<int> ParseNetstatListeningProcessIds(string output, int port)
    {
        var portToken = $":{port}";
        var result = new HashSet<int>();

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("TCP", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!line.Contains(portToken, StringComparison.Ordinal))
            {
                continue;
            }

            // Lauschende Socket: Remote 0.0.0.0:0 — keine etablierte Verbindung
            if (!line.Contains("0.0.0.0:0", StringComparison.Ordinal))
            {
                continue;
            }

            if (line.Contains("HERGESTELLT", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("ESTABLISHED", StringComparison.OrdinalIgnoreCase) ||
                line.Contains("TIME_WAIT", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var match = ListeningStatePidRegex.Match(line);
            if (!match.Success)
            {
                // Fallback: letzte Spalte = PID bei Listen-Zeilen
                var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 5 &&
                    int.TryParse(parts[^1], out var fallbackPid) &&
                    fallbackPid > 0)
                {
                    result.Add(fallbackPid);
                }

                continue;
            }

            if (int.TryParse(match.Groups[1].Value, out var pid) && pid > 0)
            {
                result.Add(pid);
            }
        }

        Logger.LogDebug(
            "netstat Port {Port}: {Count} Listener-PID(s): {Pids}",
            port,
            result.Count,
            string.Join(", ", result));

        return result.ToList();
    }

    private static async Task PumpOutputAsync(
        StreamReader reader,
        LogLevel level,
        string streamName,
        int processId,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(line))
                {
                    Logger.Log(level, "[PID {Pid} {Stream}] {Line}", processId, streamName, line);
                }
            }
        }
        catch (OperationCanceledException)
        {
            Logger.LogTrace("Output-Pump abgebrochen (PID {Pid}, {Stream})", processId, streamName);
        }
        catch (Exception ex)
        {
            Logger.LogDebug(ex, "Output-Pump beendet (PID {Pid}, {Stream})", processId, streamName);
        }
    }
}

public sealed class HiddenProcessHandle : IAsyncDisposable
{
    private readonly Process _process;
    private int _disposed;

    internal HiddenProcessHandle(Process process)
    {
        _process = process ?? throw new ArgumentNullException(nameof(process));
    }

    public Process Process => _process;

    public int ProcessId => _process.Id;

    public bool HasExited => _process.HasExited;

    public Task WaitForExitAsync(CancellationToken cancellationToken = default) =>
        _process.WaitForExitAsync(cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                await ProcessHelper.KillProcessTreeAsync(_process.Id).ConfigureAwait(false);
            }
        }
        finally
        {
            _process.Dispose();
        }
    }
}
