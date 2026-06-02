using System.Net.Http;

namespace CyberWearLauncher.Helpers;

/// <summary>
/// Wartet auf HTTP 2xx (z. B. bevor der Browser geöffnet wird).
/// </summary>
public static class HttpWaitHelper
{
    public static async Task<bool> WaitForSuccessAsync(
        string url,
        TimeSpan timeout,
        TimeSpan pollInterval,
        CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(8),
        };

        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var response = await client
                    .GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
                var code = (int)response.StatusCode;
                if (code is >= 200 and < 300)
                {
                    return true;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Dienst noch nicht bereit — erneut versuchen
            }

            await Task.Delay(pollInterval, cancellationToken).ConfigureAwait(false);
        }

        return false;
    }
}
