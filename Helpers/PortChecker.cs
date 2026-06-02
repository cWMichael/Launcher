using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using CyberWearLauncher.Logging;
using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Helpers;

public static class PortChecker
{
    private static readonly ILogger Logger = LauncherLog.For(typeof(PortChecker));

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Prüft, ob auf localhost ein TCP-Listener auf <paramref name="port"/> aktiv ist
    /// oder der Port nicht gebunden werden kann.
    /// </summary>
    public static bool IsPortInUse(int port)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);

        if (HasActiveTcpListener(port))
        {
            Logger.LogDebug("Port {Port} hat aktiven TCP-Listener (IPGlobalProperties)", port);
            return true;
        }

        if (!CanBindLoopback(port))
        {
            Logger.LogDebug("Port {Port} ist belegt (TcpListener-Bind fehlgeschlagen)", port);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Wartet bis der Port lauscht (Service bereit). Timeout → false.
    /// </summary>
    public static Task<bool> WaitForPortAsync(
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken = default) =>
        WaitForPortListeningAsync(port, timeout, cancellationToken);

    public static Task<bool> WaitForPortAsync(
        int port,
        int timeoutSeconds,
        CancellationToken cancellationToken = default) =>
        WaitForPortListeningAsync(port, TimeSpan.FromSeconds(timeoutSeconds), cancellationToken);

    /// <summary>
    /// Wartet bis ein Prozess auf <paramref name="port"/> lauscht.
    /// </summary>
    public static async Task<bool> WaitForPortListeningAsync(
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        TimeSpan? pollInterval = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);
        var interval = pollInterval ?? DefaultPollInterval;

        Logger.LogInformation(
            "Warte auf lauschenden Port {Port} (Timeout {TimeoutSeconds}s)",
            port,
            timeout.TotalSeconds);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            while (true)
            {
                timeoutCts.Token.ThrowIfCancellationRequested();

                if (IsPortInUse(port))
                {
                    Logger.LogInformation("Port {Port} lauscht", port);
                    return true;
                }

                await Task.Delay(interval, timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning("Timeout beim Warten auf Port {Port} (lauschend)", port);
            return false;
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("Warten auf Port {Port} abgebrochen", port);
            throw;
        }
    }

    /// <summary>
    /// Wartet bis der Port frei ist (kein Listener, Bind möglich).
    /// </summary>
    public static async Task<bool> WaitForPortFreeAsync(
        int port,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        TimeSpan? pollInterval = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(port);
        var interval = pollInterval ?? DefaultPollInterval;

        Logger.LogInformation(
            "Warte auf freien Port {Port} (Timeout {TimeoutSeconds}s)",
            port,
            timeout.TotalSeconds);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            while (true)
            {
                timeoutCts.Token.ThrowIfCancellationRequested();

                if (!IsPortInUse(port))
                {
                    Logger.LogInformation("Port {Port} ist frei", port);
                    return true;
                }

                await Task.Delay(interval, timeoutCts.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Logger.LogWarning("Timeout beim Warten auf freien Port {Port}", port);
            return false;
        }
        catch (OperationCanceledException)
        {
            Logger.LogInformation("Warten auf freien Port {Port} abgebrochen", port);
            throw;
        }
    }

    private static bool HasActiveTcpListener(int port)
    {
        var properties = IPGlobalProperties.GetIPGlobalProperties();
        var listeners = properties.GetActiveTcpListeners();

        foreach (var endpoint in listeners)
        {
            if (endpoint.Port == port &&
                (endpoint.Address.Equals(IPAddress.Any) ||
                 endpoint.Address.Equals(IPAddress.IPv6Any) ||
                 IPAddress.IsLoopback(endpoint.Address) ||
                 endpoint.Address.Equals(IPAddress.Loopback)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CanBindLoopback(int port)
    {
        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            return true;
        }
        catch (SocketException ex)
        {
            Logger.LogTrace(ex, "TcpListener-Bind auf Port {Port} nicht möglich", port);
            return false;
        }
        finally
        {
            try
            {
                listener?.Stop();
            }
            catch (Exception ex)
            {
                Logger.LogTrace(ex, "TcpListener.Stop auf Port {Port} fehlgeschlagen", port);
            }
        }
    }
}
