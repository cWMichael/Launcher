namespace CyberWearLauncher.Helpers;

public sealed class HttpProbeResult
{
    public bool IsSuccess { get; init; }

    public int? StatusCode { get; init; }

    public bool IsTimeout { get; init; }

    public string? ErrorMessage { get; init; }

    public string? BodySnippet { get; init; }

    public static HttpProbeResult Ok(int statusCode, string? bodySnippet = null) =>
        new()
        {
            IsSuccess = true,
            StatusCode = statusCode,
            BodySnippet = bodySnippet,
        };

    public static HttpProbeResult Fail(int? statusCode, string message, string? bodySnippet = null) =>
        new()
        {
            IsSuccess = false,
            StatusCode = statusCode,
            ErrorMessage = message,
            BodySnippet = bodySnippet,
        };

    public static HttpProbeResult TimedOut(string message) =>
        new()
        {
            IsSuccess = false,
            IsTimeout = true,
            ErrorMessage = message,
        };
}
