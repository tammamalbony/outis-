using System.Diagnostics;

namespace AgentSync.Desktop;

internal static class DesktopChatAutoRun
{
    internal static async Task Advance(
        Func<bool> hasRunnableStep, Func<CancellationToken, Task<bool>> runStep, CancellationToken cancellation)
    {
        while (!cancellation.IsCancellationRequested && hasRunnableStep())
            if (!await runStep(cancellation)) break;
    }

    internal static async Task<(bool Ready, string Result)?> Check(
        Func<(bool Ready, string Result)> check, TimeSpan budget, TimeSpan interval,
        Action<string>? waiting, CancellationToken cancellation)
    {
        var started = Stopwatch.StartNew();
        (bool Ready, string Result)? last = null;
        while (!cancellation.IsCancellationRequested)
        {
            var result = await Task.Run(check);
            last = result;
            if (result.Ready || started.Elapsed >= budget || cancellation.IsCancellationRequested)
                return result;

            waiting?.Invoke(result.Result);
            var remaining = budget - started.Elapsed;
            if (remaining <= TimeSpan.Zero) break;
            try { await Task.Delay(remaining < interval ? remaining : interval, cancellation); }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { break; }
        }
        // Keep the last completed observation in the report even if Stop interrupted a wait.
        return last;
    }
}
