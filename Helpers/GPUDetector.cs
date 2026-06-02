using System.Text;
using CyberWearLauncher.Logging;
using CyberWearLauncher.Models;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Helpers;

public static class GPUDetector
{
    private static readonly ILogger Logger = LauncherLog.For(typeof(GPUDetector));

    private const string NvidiaSmiArguments =
        "--query-gpu=name,memory.total,driver_version --format=csv,noheader";

    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(10);

    private static readonly string[] NvidiaSmiCandidates =
    [
        "nvidia-smi",
        @"C:\Program Files\NVIDIA Corporation\NVSMI\nvidia-smi.exe",
        @"C:\Windows\System32\nvidia-smi.exe",
    ];

    public static Task<GPUInfo> GetGPUInfoAsync(CancellationToken cancellationToken = default) =>
        GetGPUInfoAsync(DefaultCommandTimeout, cancellationToken);

    public static async Task<GPUInfo> GetGPUInfoAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        var executable = ResolveNvidiaSmiExecutable();
        if (executable is null)
        {
            Logger.LogInformation("nvidia-smi nicht im PATH oder Standardpfaden gefunden");
            return GPUInfo.NotDetected("nvidia-smi nicht gefunden");
        }

        try
        {
            Logger.LogDebug("Starte nvidia-smi: {Path}", executable);

            var result = await ProcessHelper.RunCommandCaptureAsync(
                    executable,
                    NvidiaSmiArguments,
                    timeout,
                    cancellationToken)
                .ConfigureAwait(false);

            if (result.ExitCode != 0)
            {
                var error = string.IsNullOrWhiteSpace(result.StandardError)
                    ? $"ExitCode {result.ExitCode}"
                    : result.StandardError.Trim();

                Logger.LogWarning("nvidia-smi fehlgeschlagen: {Error}", error);
                return GPUInfo.NotDetected(error);
            }

            var gpu = ParseNvidiaSmiOutput(result.StandardOutput);
            if (gpu.IsDetected)
            {
                Logger.LogInformation("GPU erkannt: {Gpu}", gpu);
            }
            else
            {
                Logger.LogWarning("nvidia-smi-Ausgabe konnte nicht geparst werden");
            }

            return gpu;
        }
        catch (TimeoutException ex)
        {
            Logger.LogWarning(ex, "nvidia-smi Timeout nach {Seconds}s", timeout.TotalSeconds);
            return GPUInfo.NotDetected($"Timeout ({timeout.TotalSeconds:F0}s)");
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("nvidia-smi abgebrochen");
            throw;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "GPU-Erkennung fehlgeschlagen");
            return GPUInfo.NotDetected(ex.Message);
        }
    }

    internal static string? ResolveNvidiaSmiExecutable()
    {
        foreach (var candidate in NvidiaSmiCandidates)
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

    internal static GPUInfo ParseNvidiaSmiOutput(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return GPUInfo.NotDetected("leere nvidia-smi-Ausgabe");
        }

        foreach (var rawLine in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            var fields = SplitCsvLine(line);
            if (fields.Count < 3)
            {
                Logger.LogDebug("nvidia-smi Zeile ignoriert (zu wenig Felder): {Line}", line);
                continue;
            }

            var name = fields[0].Trim();
            var memory = fields[1].Trim();
            var driver = fields[2].Trim();

            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            return new GPUInfo
            {
                Name = name,
                MemoryTotal = memory,
                DriverVersion = driver,
            };
        }

        return GPUInfo.NotDetected("keine gültige GPU-Zeile in nvidia-smi-Ausgabe");
    }

    private static List<string> SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];

            if (ch == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    current.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }

                continue;
            }

            if (ch == ',' && !inQuotes)
            {
                fields.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        fields.Add(current.ToString());
        return fields;
    }
}
