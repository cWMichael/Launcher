using System.Text.RegularExpressions;

namespace CyberWearLauncher.Services;

/// <summary>
/// Produktive cyberCut-Pro-Installation (nicht C:\Projects\cyberCut-Pro Referenzkopie).
/// </summary>
public static class CyberCutProPaths
{
    public const string ProductFolderName = "cyberCut-Pro";

    public static string InstallRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        ProductFolderName);

    public static string ControlCenterCmd { get; } = Path.Combine(InstallRoot, "cyberCut-Pro-ControlCenter.cmd");

    public static string CommonScript { get; } = Path.Combine(InstallRoot, "scripts", "lib", "Common.ps1");

    public static string ControlCenterScript { get; } =
        Path.Combine(InstallRoot, "scripts", "Show-cyberCutProControlCenter.ps1");

    public static string WatcherScript { get; } =
        Path.Combine(InstallRoot, "scripts", "Start-ArtikelFreistellung.ps1");

    public static string InputFolder { get; } = Path.Combine(InstallRoot, "Artikel", "Eingang");

    public static bool IsInstalled =>
        Directory.Exists(InstallRoot) &&
        File.Exists(ControlCenterCmd) &&
        File.Exists(CommonScript);

    public static string TryReadInstalledVersion()
    {
        if (!File.Exists(CommonScript))
        {
            return "—";
        }

        try
        {
            var text = File.ReadAllText(CommonScript);
            var match = Regex.Match(text, @"function\s+Get-CyberCutProVersion\s*\{[^}]*return\s+'([^']+)'", RegexOptions.Singleline);
            return match.Success ? match.Groups[1].Value : "—";
        }
        catch
        {
            return "—";
        }
    }
}
