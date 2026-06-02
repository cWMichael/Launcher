using System.Diagnostics;

namespace CyberWearLauncher.Helpers;

public static class ProcessExitProbe
{
    public static async Task<(bool StillRunning, int? ExitCode)> WaitForEarlyExitAsync(
        Process process,
        TimeSpan observeWindow,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + observeWindow;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                if (process.HasExited)
                {
                    return (false, process.ExitCode);
                }
            }
            catch (InvalidOperationException)
            {
                return (false, null);
            }

            await Task.Delay(TimeSpan.FromMilliseconds(200), cancellationToken).ConfigureAwait(false);
        }

        return (true, null);
    }
}
