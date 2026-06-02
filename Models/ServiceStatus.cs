namespace CyberWearLauncher.Models;

public enum ServiceState
{
    Running,
    Stopped,
    Starting,
    Stopping,
    Error,
}

public sealed class ServiceStatus
{
    public ServiceState State { get; init; }

    public string Message { get; init; } = string.Empty;

    public DateTime LastChecked { get; init; }

    public static ServiceStatus Create(ServiceState state, string message) =>
        new()
        {
            State = state,
            Message = message ?? string.Empty,
            LastChecked = DateTime.UtcNow,
        };

    public bool IsOperational => State is ServiceState.Running or ServiceState.Starting;

    public override string ToString() => $"{State}: {Message}";
}
