namespace OpenSynapse.App.Views;

// Used on the UI thread: pending edits to one setting replace each other.
internal sealed class SettingApplyQueue
{
    private readonly LinkedList<(object Key, Func<Task> Apply)> _pending = new();
    internal Task WhenIdle { get; private set; } = Task.CompletedTask;

    internal void Enqueue(object key, Func<Task> apply)
    {
        for (var node = _pending.First; node is not null; node = node.Next)
        {
            if (!Equals(node.Value.Key, key)) continue;
            node.Value = (key, apply);
            return;
        }
        _pending.AddLast((key, apply));
        if (!WhenIdle.IsCompleted) return;
        // The first apply can re-enter panel cleanup before it reaches an await.
        var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        WhenIdle = idle.Task;
        _ = DrainAsync(idle);
    }

    private async Task DrainAsync(TaskCompletionSource idle)
    {
        Exception? failure = null;
        while (_pending.First is { } next)
        {
            _pending.RemoveFirst();
            try { await next.Value.Apply(); }
            catch (Exception error) { failure ??= error; }
        }
        if (failure is OperationCanceledException cancelled) idle.SetCanceled(cancelled.CancellationToken);
        else if (failure is not null) idle.SetException(failure);
        else idle.SetResult();
    }
}
