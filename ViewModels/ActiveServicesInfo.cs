namespace CyberWearLauncher.ViewModels;

public sealed class ActiveServicesInfo
{
    public bool OllamaActive { get; init; }

    public bool CyberFlowActive { get; init; }

    public bool OpenWebUiActive { get; init; }

    public bool CyberCutProActive { get; init; }

    public bool EchoActive { get; init; }

    public bool HasAnyActive =>
        OllamaActive || CyberFlowActive || OpenWebUiActive || CyberCutProActive || EchoActive;

    public string BuildSummary()
    {
        if (!HasAnyActive)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        if (OllamaActive)
        {
            parts.Add("Ollama");
        }

        if (CyberFlowActive)
        {
            parts.Add("cyberFlow");
        }

        if (OpenWebUiActive)
        {
            parts.Add("Open WebUI");
        }

        if (CyberCutProActive)
        {
            parts.Add("cyberCut-Pro");
        }

        if (EchoActive)
        {
            parts.Add("ECHO");
        }

        return string.Join(", ", parts);
    }
}
