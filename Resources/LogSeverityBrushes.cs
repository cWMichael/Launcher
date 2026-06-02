using System.Windows.Media;
using CyberWearLauncher.ViewModels;

namespace CyberWearLauncher.Resources;

public static class LogSeverityBrushes
{
    public static Brush Info { get; }

    public static Brush Success { get; }

    public static Brush Warning { get; }

    public static Brush Error { get; }

    /// <summary>Transparenter Hintergrund fuer unauffaellige Log-Zeilen.</summary>
    public static Brush TransparentBackground { get; }

    /// <summary>Dezent abgedunkeltes Rot — Error-Zeilen heben sich klar vom dunklen Card-BG ab.</summary>
    public static Brush ErrorBackground { get; }

    static LogSeverityBrushes()
    {
        Info = Freeze(new SolidColorBrush(Color.FromRgb(200, 200, 200)));
        Success = Freeze(new SolidColorBrush(Color.FromRgb(194, 213, 0)));
        Warning = Freeze(new SolidColorBrush(Color.FromRgb(255, 193, 7)));
        Error = Freeze(new SolidColorBrush(Color.FromRgb(244, 67, 54)));

        TransparentBackground = Freeze(new SolidColorBrush(Colors.Transparent));
        // ~12% Alpha auf rotem Grundton — gut sichtbar, aber nicht aggressiv
        ErrorBackground = Freeze(new SolidColorBrush(Color.FromArgb(0x20, 0xF4, 0x43, 0x36)));
    }

    public static Brush ForSeverity(LogSeverity severity) =>
        severity switch
        {
            LogSeverity.Success => Success,
            LogSeverity.Warning => Warning,
            LogSeverity.Error => Error,
            _ => Info,
        };

    public static Brush BackgroundForSeverity(LogSeverity severity) =>
        severity switch
        {
            LogSeverity.Error => ErrorBackground,
            _ => TransparentBackground,
        };

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        if (brush.CanFreeze)
        {
            brush.Freeze();
        }

        return brush;
    }
}
