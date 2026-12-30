using System.Collections.Concurrent;

namespace OpenSynapse.Windows.Protocols;

// The OS owns the collection, not any particular device service. A timed-out worker
// still owns the endpoint and the host's maintenance lease until native I/O completes.
internal static class HidEndpointGate
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    internal static SemaphoreSlim For(string devicePath) => Gates.GetOrAdd(devicePath, static _ => new(1, 1));

    private static readonly ConcurrentDictionary<string, (Task Worker, long Since)> Pending =
        new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsNativeCallPending(string devicePath) =>
        Pending.TryGetValue(devicePath, out var pending) && !pending.Worker.IsCompleted;

    // Hold the endpoint gate while the old transfer drains. All GETs share one deadline per worker.
    internal static async ValueTask DrainAsync(string devicePath, int timeoutMs, CancellationToken cancellationToken)
    {
        if (!Pending.TryGetValue(devicePath, out var pending) || pending.Worker.IsCompleted) return;
        var remaining = timeoutMs - (Environment.TickCount64 - pending.Since);
        if (remaining > 0)
        {
            // Only completion matters here; the original caller owns its failure.
            await pending.Worker.WaitAsync(TimeSpan.FromMilliseconds(remaining), cancellationToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal static void ThrowIfNativeCallPending(string devicePath)
    {
        if (IsNativeCallPending(devicePath))
            throw new IOException("The previous HID operation is still unwinding; reconnect after it completes.");
    }

    internal static void TrackPendingCall(string devicePath, Task task, IDisposable maintenance)
    {
        var pending = (Worker: task, Since: Environment.TickCount64);
        Pending[devicePath] = pending;
        _ = task.ContinueWith(_ =>
        {
            Pending.TryRemove(new(devicePath, pending));
            maintenance.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
