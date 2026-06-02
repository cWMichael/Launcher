namespace CyberWearLauncher.Services;

/// <summary>
/// LAN-Pilot: feste Server-IP. Browser-URLs nutzen die IP;
/// Health-Probes laufen lokal über 127.0.0.1.
/// </summary>
public static class InternalUrls
{
    /// <summary>cyberKI im LAN (Open WebUI).</summary>
    public const string PilotServerIp = "192.168.20.106";

    public const string FlowHost = "localhost";
    public const string CyberKiHost = "localhost";

    public const int FlowPort = 8081;
    public const int CyberKiPort = 3000;

    public static string FlowLogin => $"http://{FlowHost}:{FlowPort}/login";

    public static string FlowHealthLocal => $"http://127.0.0.1:{FlowPort}/api/v1/health";

    public static string FlowLoginProbeLocal => $"http://127.0.0.1:{FlowPort}/login";

    public static string CyberKiWeb => $"http://{CyberKiHost}:{CyberKiPort}";

    public static string CyberKiHealthLocal => $"http://127.0.0.1:{CyberKiPort}";

    public static TimeSpan BrowserWaitTimeout => TimeSpan.FromSeconds(60);

    public static TimeSpan BrowserPollInterval => TimeSpan.FromSeconds(2);

    // ── ECHO ──────────────────────────────────────────────────────────────────
    public const int EchoPort = 8000;

    public static string EchoHealthLocal => $"http://127.0.0.1:{EchoPort}/health";

    public static string EchoSplash => $"http://localhost:{EchoPort}/splash.html";
}
