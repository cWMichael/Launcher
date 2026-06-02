using System.Windows;
using CyberWearLauncher.Helpers;
using CyberWearLauncher.Logging;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Global\CyberWear.CyberWearLauncher.SingleInstance";

    private static Mutex? _singleInstanceMutex;

    private static readonly ILogger Logger = LauncherLog.For<App>();

    protected override void OnStartup(StartupEventArgs e)
    {
        if (!TryAcquireSingleInstance())
        {
            MessageBox.Show(
                "Der cyber-Wear Tools Launcher 2.0 läuft bereits.\n\nBitte das geöffnete Fenster verwenden.",
                "cyber-Wear Launcher 2.0",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DesktopShortcutHelper.EnsureDesktopShortcut();
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        ReleaseSingleInstance();
        base.OnExit(e);
    }

    private static bool TryAcquireSingleInstance()
    {
        try
        {
            _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
            if (!createdNew)
            {
                _singleInstanceMutex.Dispose();
                _singleInstanceMutex = null;
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Single-Instance-Prüfung fehlgeschlagen — Start wird fortgesetzt.");
            return true;
        }
    }

    private static void ReleaseSingleInstance()
    {
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // ignore on shutdown
        }
        finally
        {
            _singleInstanceMutex = null;
        }
    }
}
