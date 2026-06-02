using System.Net.Http;
using System.Text.Json;

namespace CyberWearLauncher.Helpers;

public static class HttpProbeHelper
{
    public const int DefaultMaxBodyChars = 512;

    /// <param name="maxBodyChars">0 = unbegrenzt; Standard 512 fuer Health-Snippets.</param>
    public static async Task<HttpProbeResult> GetAsync(
        HttpClient client,
        string url,
        TimeSpan timeout,
        CancellationToken cancellationToken = default,
        int maxBodyChars = DefaultMaxBodyChars)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            using var response = await client
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token)
                .ConfigureAwait(false);

            var bodySnippet = await ReadBodySnippetAsync(response, timeoutCts.Token, maxBodyChars)
                .ConfigureAwait(false);
            var code = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                return HttpProbeResult.Ok(code, bodySnippet);
            }

            return HttpProbeResult.Fail(code, $"HTTP {code}", bodySnippet);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return HttpProbeResult.TimedOut($"Timeout nach {timeout.TotalSeconds:F0}s: {url}");
        }
        catch (HttpRequestException ex)
        {
            return HttpProbeResult.Fail(null, ex.Message);
        }
    }

    public static async Task<(bool IsValid, string? Error)> TryParseJsonAsync(
        HttpProbeResult probe,
        CancellationToken cancellationToken = default)
    {
        if (!probe.IsSuccess || string.IsNullOrWhiteSpace(probe.BodySnippet))
        {
            return (false, probe.ErrorMessage ?? "Keine Antwort");
        }

        try
        {
            using var document = JsonDocument.Parse(probe.BodySnippet);
            return (true, null);
        }
        catch (JsonException ex)
        {
            return (false, $"Ungültiges JSON: {ex.Message}");
        }
    }

    public static string TruncateForLog(string? text, int maxLen = 500) =>
        string.IsNullOrEmpty(text)
            ? "(leer)"
            : text.Length <= maxLen
                ? text
                : text[..maxLen] + "…";

    private static async Task<string?> ReadBodySnippetAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken,
        int maxBodyChars)
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            if (maxBodyChars <= 0 || text.Length <= maxBodyChars)
            {
                return text;
            }

            return text[..maxBodyChars];
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }
}
