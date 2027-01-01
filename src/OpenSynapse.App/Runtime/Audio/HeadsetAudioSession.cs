using OpenSynapse.App.Runtime;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

// The connection owns its runtime, so changing pages cannot stop a software effect.
internal sealed class HeadsetAudioSession(RazerHeadsetAudioConnection connection, HeadsetAudioRuntime runtime)
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _operations = new(1, 1);
    private readonly object _stopGate = new();
    private Task? _stopTask;
    private const int RecoveryAttempts = 3;
    private int _thxAttempts = RecoveryAttempts;

    internal RazerHeadsetAudioConnection Connection { get; } = connection;
    internal HeadsetAudioRuntime Runtime { get; } = runtime;

    internal void RequestThxRecovery() => Interlocked.Exchange(ref _thxAttempts, RecoveryAttempts);

    internal Task RecoverThxIfPendingAsync(Func<bool> isBusy, Func<bool, CancellationToken, Task<bool>> recover, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _thxAttempts) == 0) return Task.CompletedTask;
        return RunAsync(async token =>
        {
            if (_thxAttempts == 0 || isBusy()) return;
            var remaining = Interlocked.Decrement(ref _thxAttempts);
            if (await recover(remaining == RecoveryAttempts - 1, token))
            {
                // A second wake during this read still needs its own fresh endpoint.
                Interlocked.CompareExchange(ref _thxAttempts, 0, remaining);
            }
        }, cancellationToken);
    }

    internal async Task<bool> RunAsync(
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            await _operations.WaitAsync(linked.Token);
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                await action(linked.Token);
                return !linked.IsCancellationRequested;
            }
            finally { _operations.Release(); }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return false;
        }
    }

    internal Task StopAsync()
    {
        lock (_stopGate) return _stopTask ??= StopCoreAsync();
    }

    internal void CancelOperations() => _lifetime.Cancel();

    private async Task StopCoreAsync()
    {
        _lifetime.Cancel();
        await _operations.WaitAsync();
        try { await Runtime.DisposeAsync(); }
        finally { _operations.Release(); }
    }
}
