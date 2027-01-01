using System.Collections.Concurrent;

namespace OpenSynapse.Windows.Protocols;

// The OS owns the collection, not any particular device service. A timed-out worker
// still owns the endpoint and the host's maintenance lease until native I/O completes.
internal static class HidEndpointGate
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    internal static SemaphoreSlim For(string devicePath) => Gates.GetOrAdd(devicePath, static _ => new(1, 1));

    // Output reserves maintenance while queued; short features reserve it only after admission.
    internal static Task<byte[]> ExchangeAsync(string path, TimeSpan wait, string occupied,
        CancellationToken token, Func<string, IDisposable> enterOperation, bool reserveWhileQueued,
        Func<Action<Task>, Task<byte[]>> exchange) =>
        RunAsync(path, For(path), token, () => enterOperation(path), reserveWhileQueued, exchange, wait, occupied);

    internal static async Task<T> RunAsync<T>(string? path, SemaphoreSlim gate, CancellationToken token,
        Func<IDisposable>? enterOperation, bool reserveWhileQueued, Func<Action<Task>, Task<T>> exchange,
        TimeSpan? wait = null, string? occupied = null, Func<ValueTask>? checkPending = null)
    {
        var lease = reserveWhileQueued ? enterOperation?.Invoke() : null;
        Task? pending = null;
        var acquired = false;
        try
        {
            acquired = await gate.WaitAsync(wait ?? Timeout.InfiniteTimeSpan, token).ConfigureAwait(false);
            if (!acquired) throw new TimeoutException(occupied);
            token.ThrowIfCancellationRequested();
            if (checkPending is not null) await checkPending().ConfigureAwait(false);
            else if (path is not null) ThrowIfNativeCallPending(path);
            lease ??= enterOperation?.Invoke();
            return await exchange(worker => pending = worker).ConfigureAwait(false);
        }
        finally
        {
            if (!acquired) lease?.Dispose();
            else if (reserveWhileQueued && pending is null)
            {
                gate.Release();
                lease?.Dispose();
            }
            else Release(path, gate, lease, pending);
        }
    }

    // Transfer the original lease under the gate. A maintenance drain may already be waiting.
    internal static void Release(string? path, SemaphoreSlim gate, IDisposable? lease, Task? pending)
    {
        try
        {
            if (path is not null && lease is not null && pending is { IsCompleted: false })
                TrackPendingCall(path, pending, lease);
            else lease?.Dispose();
        }
        finally { gate.Release(); }
    }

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
        _ = task.ContinueWith(completed =>
        {
            _ = completed.Exception;
            Pending.TryRemove(new(devicePath, pending));
            maintenance.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
