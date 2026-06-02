namespace CyberWearLauncher.Services;

/// <summary>
/// Lokale Marketing-Notizen (statische HTML, nur für den eigenen Rechner).
/// Primär: fester Arbeitsordner unter C:\Projects\Marketing Notizen.
/// Fallback: Assets neben der Launcher-EXE (z. B. nach Publish ohne diesen Ordner).
/// </summary>
public static class MarketingNotesPaths
{
    public const string FileName = "marketing-notizen.html";

    /// <summary>Dein Arbeitsordner (Leerzeichen im Pfad).</summary>
    public static string PreferredDirectory { get; } =
        Path.Combine(@"C:\Projects", "Marketing Notizen");

    public static string PreferredPath { get; } =
        Path.Combine(PreferredDirectory, FileName);

    public static string? ResolveExistingPath()
    {
        if (File.Exists(PreferredPath))
        {
            return Path.GetFullPath(PreferredPath);
        }

        var baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDir))
        {
            var bundled = new[]
            {
                Path.Combine(baseDir, "Assets", FileName),
                Path.Combine(baseDir, FileName),
            };
            foreach (var p in bundled)
            {
                if (File.Exists(p))
                {
                    return Path.GetFullPath(p);
                }
            }
        }

        return null;
    }
}
