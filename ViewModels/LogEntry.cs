using System.Windows;
using System.Windows.Media;
using CyberWearLauncher.Resources;

namespace CyberWearLauncher.ViewModels;

public sealed class LogEntry
{
    public LogEntry(DateTime timestamp, LogSeverity severity, string message)
    {
        Timestamp = timestamp;
        Severity = severity;
        Message = message ?? string.Empty;
        ForegroundBrush = LogSeverityBrushes.ForSeverity(severity);
        BackgroundBrush = LogSeverityBrushes.BackgroundForSeverity(severity);
        FontWeight = severity is LogSeverity.Error or LogSeverity.Warning
            ? FontWeights.SemiBold
            : FontWeights.Normal;
    }

    public DateTime Timestamp { get; }

    public LogSeverity Severity { get; }

    public string Message { get; }

    public Brush ForegroundBrush { get; }

    /// <summary>Dezenter Hintergrund nur fuer Error-Zeilen — macht Fehler im Log sofort sichtbar.</summary>
    public Brush BackgroundBrush { get; }

    public FontWeight FontWeight { get; }

    public string DisplayText => $"[{Timestamp:HH:mm:ss}] {Message}";
}
