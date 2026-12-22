namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Serializes one setting's device writes while replacing an older queued edit
/// that has not started yet. Superseded callers complete with false immediately.
/// </summary>
internal sealed class LatestWriteQueue
{
    private readonly object _gate = new();
    private (Func<CancellationToken, Task<bool>> Write, CancellationToken Token,
        TaskCompletionSource<bool> Completion)? _pending;
    private bool _running;
    private TaskCompletionSource _idle = Completed();

    private static TaskCompletionSource Completed()
    {
        var source = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        source.SetResult();
        return source;
    }

    internal Task WaitForIdleAsync(CancellationToken cancellationToken = default)
    {
        Task idle;
        lock (_gate) idle = _idle.Task;
        return idle.WaitAsync(cancellationToken);
    }

    internal Task<bool> Enqueue(
        Func<CancellationToken, Task<bool>> write,
        CancellationToken cancellationToken = default)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_pending is { } superseded)
                superseded.Completion.TrySetResult(false);
            _pending = (write, cancellationToken, completion);
            if (_running) return completion.Task;
            _running = true;
            _idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = DrainAsync();
        }
        return completion.Task;
    }

    private async Task DrainAsync()
    {
        while (true)
        {
            (Func<CancellationToken, Task<bool>> Write, CancellationToken Token,
                TaskCompletionSource<bool> Completion) pending;
            lock (_gate)
            {
                if (_pending is not { } next)
                {
                    _running = false;
                    _idle.TrySetResult();
                    return;
                }
                pending = next;
                _pending = null;
            }

            if (pending.Token.IsCancellationRequested)
            {
                pending.Completion.TrySetResult(false);
                continue;
            }

            try
            {
                pending.Completion.TrySetResult(
                    await pending.Write(pending.Token).ConfigureAwait(false));
            }
            catch (OperationCanceledException) when (pending.Token.IsCancellationRequested)
            {
                pending.Completion.TrySetResult(false);
            }
            catch (Exception exception)
            {
                pending.Completion.TrySetException(exception);
            }
        }
    }
}
