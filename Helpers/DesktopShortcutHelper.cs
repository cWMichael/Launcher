using System.IO;
using System.Runtime.InteropServices;
using CyberWearLauncher.Logging;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Helpers;

/// <summary>
/// Desktop-Verknüpfungen für den Launcher 2.0 (aktualisiert auch die Legacy-„cyberFlow“-Verknüpfung).
/// </summary>
public static class DesktopShortcutHelper
{
    public const string PrimaryShortcutFileName = "cyber-Wear Launcher 2.0.lnk";

    public const string LegacyShortcutFileName = "cyberFlow.lnk";

    private const string ShortcutDescription = "cyber-Wear Tools Launcher 2.0";

    private static readonly ILogger Logger = LauncherLog.For(typeof(DesktopShortcutHelper));

    public static void EnsureDesktopShortcut()
    {
        try
        {
            var exePath = ResolveLauncherExePath();
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
            {
                Logger.LogWarning("Desktop-Verknüpfung übersprungen: EXE-Pfad nicht ermittelbar.");
                return;
            }

            exePath = Path.GetFullPath(exePath);
            var desktopDir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            EnsureShortcut(Path.Combine(desktopDir, PrimaryShortcutFileName), exePath);
            EnsureShortcut(Path.Combine(desktopDir, LegacyShortcutFileName), exePath);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Desktop-Verknüpfung konnte nicht erstellt werden.");
        }
    }

    private static void EnsureShortcut(string linkPath, string exePath)
    {
        if (File.Exists(linkPath) && ShortcutPointsTo(linkPath, exePath))
        {
            Logger.LogDebug("Desktop-Verknüpfung bereits korrekt: {Path}", linkPath);
            return;
        }

        CreateOrUpdateShortcut(linkPath, exePath);
        Logger.LogInformation("Desktop-Verknüpfung erstellt: {Path} → {Target}", linkPath, exePath);
    }

    private static string? ResolveLauncherExePath()
    {
        if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
        {
            return Environment.ProcessPath;
        }

        var baseDir = AppContext.BaseDirectory;
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            return null;
        }

        var exePath = Path.Combine(baseDir, "CyberWearLauncher.exe");
        return File.Exists(exePath) ? exePath : null;
    }

    private static bool ShortcutPointsTo(string linkPath, string exePath)
    {
        try
        {
            var target = ResolveShortcutTarget(linkPath);
            if (string.IsNullOrWhiteSpace(target))
            {
                return false;
            }

            return string.Equals(
                Path.GetFullPath(target),
                Path.GetFullPath(exePath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static string? ResolveShortcutTarget(string linkPath)
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType is null)
        {
            return null;
        }

        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell is null)
        {
            return null;
        }

        try
        {
            dynamic shortcut = shell.CreateShortcut(linkPath);
            return (string)shortcut.TargetPath;
        }
        finally
        {
            if (Marshal.IsComObject(shell))
            {
                Marshal.ReleaseComObject(shell);
            }
        }
    }

    private static void CreateOrUpdateShortcut(string linkPath, string exePath)
    {
        var workDir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrWhiteSpace(workDir))
        {
            workDir = Environment.CurrentDirectory;
        }

        var shellType = Type.GetTypeFromProgID("WScript.Shell")
            ?? throw new InvalidOperationException("WScript.Shell nicht verfügbar.");

        dynamic shell = Activator.CreateInstance(shellType)
            ?? throw new InvalidOperationException("WScript.Shell konnte nicht instanziiert werden.");

        try
        {
            dynamic shortcut = shell.CreateShortcut(linkPath);
            shortcut.TargetPath = exePath;
            shortcut.WorkingDirectory = workDir;
            shortcut.Description = ShortcutDescription;
            shortcut.IconLocation = $"{exePath},0";
            shortcut.Save();
        }
        finally
        {
            if (Marshal.IsComObject(shell))
            {
                Marshal.ReleaseComObject(shell);
            }
        }
    }
}
