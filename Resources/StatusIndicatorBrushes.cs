using System.Windows.Media;
using CyberWearLauncher.Models;

namespace CyberWearLauncher.Resources;

public static class StatusIndicatorBrushes
{
    public static Brush Unknown { get; }

    public static Brush Running { get; }

    public static Brush Transition { get; }

    public static Brush Error { get; }

    public static Brush Stopped { get; }

    static StatusIndicatorBrushes()
    {
        Unknown = Freeze(new SolidColorBrush(Color.FromRgb(158, 158, 158)));
        Running = Freeze(new SolidColorBrush(Color.FromRgb(76, 175, 80)));
        Transition = Freeze(new SolidColorBrush(Color.FromRgb(255, 193, 7)));
        Error = Freeze(new SolidColorBrush(Color.FromRgb(244, 67, 54)));
        Stopped = Freeze(new SolidColorBrush(Color.FromRgb(158, 158, 158)));
    }

    public static Brush ForState(ServiceState state) =>
        state switch
        {
            ServiceState.Running => Running,
            ServiceState.Starting or ServiceState.Stopping => Transition,
            ServiceState.Error => Error,
            _ => Stopped,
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
