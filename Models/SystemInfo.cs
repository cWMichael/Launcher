namespace CyberWearLauncher.Models;

public sealed class SystemInfo
{
    public GPUInfo Gpu { get; init; } = GPUInfo.NotDetected(string.Empty);

    public string GPUName => Gpu.Name;

    public string GPUMemory => Gpu.MemoryTotal;

    public bool OllamaRunning { get; init; }

    public bool DockerRunning { get; init; }

    public IReadOnlyList<string> OllamaModels { get; init; } = Array.Empty<string>();

    public static SystemInfo Empty() =>
        new()
        {
            Gpu = GPUInfo.NotDetected(string.Empty),
            OllamaRunning = false,
            DockerRunning = false,
            OllamaModels = Array.Empty<string>(),
        };
}
