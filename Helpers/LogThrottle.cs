namespace CyberWearLauncher.Helpers;

/// <summary>
/// Unterdrückt wiederholte Log-Einträge mit gleichem Schlüssel für ein Intervall.
/// </summary>
public sealed class LogThrottle
{
    private readonly TimeSpan _interval;

    private readonly object _sync = new();

    private readonly Dictionary<string, DateTimeOffset> _lastLogged = new(StringComparer.Ordinal);

    public LogThrottle(TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }

        _interval = interval;
    }

    public bool ShouldLog(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        var now = DateTimeOffset.UtcNow;

        lock (_sync)
        {
            if (_lastLogged.TryGetValue(key, out var last) && now - last < _interval)
            {
                return false;
            }

            _lastLogged[key] = now;
            return true;
        }
    }

    public void Reset(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        lock (_sync)
        {
            _lastLogged.Remove(key);
        }
    }
}
