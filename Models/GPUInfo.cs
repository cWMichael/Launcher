namespace CyberWearLauncher.Models;

/// <summary>
/// NVIDIA-GPU-Informationen aus nvidia-smi.
/// </summary>
public sealed class GPUInfo
{
    public string Name { get; init; } = string.Empty;

    public string MemoryTotal { get; init; } = string.Empty;

    public string DriverVersion { get; init; } = string.Empty;

    /// <summary>
    /// Grund wenn <see cref="IsDetected"/> false ist (z. B. Timeout, nvidia-smi fehlt).
    /// </summary>
    public string? DetectionMessage { get; init; }

    public bool IsDetected => !string.IsNullOrWhiteSpace(Name);

    public static GPUInfo NotDetected(string? message = null) =>
        new()
        {
            DetectionMessage = message,
        };

    public override string ToString()
    {
        if (!IsDetected)
        {
            return string.IsNullOrWhiteSpace(DetectionMessage)
                ? "GPU: nicht erkannt"
                : $"GPU: nicht erkannt ({DetectionMessage})";
        }

        return $"{Name} | {MemoryTotal} | Treiber {DriverVersion}";
    }
}
