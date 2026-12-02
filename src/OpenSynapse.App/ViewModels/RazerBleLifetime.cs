namespace OpenSynapse.App.ViewModels;

internal sealed class RazerBleLifetime
{
    private readonly CancellationTokenSource _stop = new();
    private readonly object _stopGate = new();
    private int _pending;
    private TaskCompletionSource? _drained;
    private Task? _stopTask;

    internal bool IsStopped => _stop.IsCancellationRequested;

    internal Task RunAsync(Func<CancellationToken, Task> action, CancellationToken token = default) =>
        RunAsync(async lifetime => { await action(lifetime); return true; }, token);

    internal async Task<bool> RunAsync(Func<CancellationToken, Task<bool>> action, CancellationToken token = default)
    {
        // WinUI may drop ExecutionContext; count work on the VM, not an ambient owner.
        lock (_stopGate)
        {
            if (IsStopped) return false;
            _pending++;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
            linked.Token.ThrowIfCancellationRequested();
            return await action(linked.Token);
        }
        catch (OperationCanceledException) when (IsStopped && !token.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            lock (_stopGate)
                if (--_pending == 0) _drained?.TrySetResult();
        }
    }

    internal Task StopAsync(Action cleanup)
    {
        _stop.Cancel();
        lock (_stopGate) return _stopTask ??= StopCoreAsync(cleanup);
    }

    private async Task StopCoreAsync(Action cleanup)
    {
        Task drained;
        lock (_stopGate)
        {
            drained = _pending == 0 ? Task.CompletedTask :
                (_drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        await drained.ConfigureAwait(false);
        await Task.Run(cleanup).ConfigureAwait(false);
    }
}
