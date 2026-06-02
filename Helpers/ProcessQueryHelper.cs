using System.Management;
using CyberWearLauncher.Logging;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Helpers;

public static class ProcessQueryHelper
{
    private static readonly ILogger Logger = LauncherLog.For(typeof(ProcessQueryHelper));

    private static readonly string[] ShellProcessNames = ["pwsh", "powershell", "pwsh.exe", "powershell.exe"];

    public static IReadOnlyList<int> FindProcessIdsByCommandLine(
        string commandLineMarker,
        string? pathMarker = null)
    {
        if (string.IsNullOrWhiteSpace(commandLineMarker))
        {
            throw new ArgumentException("Marker darf nicht leer sein.", nameof(commandLineMarker));
        }

        var results = new List<int>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT ProcessId, Name, CommandLine FROM Win32_Process");

            foreach (var obj in searcher.Get().OfType<ManagementObject>())
            {
                using (obj)
                {
                    var name = obj["Name"]?.ToString() ?? string.Empty;
                    if (!ShellProcessNames.Any(
                            n => name.Equals(n, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    var commandLine = obj["CommandLine"]?.ToString() ?? string.Empty;
                    if (!commandLine.Contains(commandLineMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!string.IsNullOrWhiteSpace(pathMarker) &&
                        !commandLine.Contains(pathMarker, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (int.TryParse(obj["ProcessId"]?.ToString(), out var pid) && pid > 0)
                    {
                        results.Add(pid);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Prozessabfrage (WMI) fehlgeschlagen");
        }

        return results;
    }
}
