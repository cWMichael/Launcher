using Microsoft.Extensions.Logging;

namespace CyberWearLauncher.Logging;

/// <summary>
/// Zentrale Logger-Factory für Helper und Services (ohne UI-Abhängigkeit).
/// </summary>
internal static class LauncherLog
{
    private static readonly Lazy<ILoggerFactory> Factory = new(CreateFactory);

    internal static ILogger For<T>() => Factory.Value.CreateLogger<T>();

    internal static ILogger For(Type type) => Factory.Value.CreateLogger(type);

    private static ILoggerFactory CreateFactory() =>
        LoggerFactory.Create(builder =>
        {
            builder.AddDebug();
            builder.SetMinimumLevel(LogLevel.Debug);
        });
}
