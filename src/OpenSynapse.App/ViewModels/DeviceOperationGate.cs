namespace OpenSynapse.App.ViewModels;

/// <summary>
/// The app-wide device write gate. Rule transitions re-enter it from inside a
/// refresh pass when the lighting owner hands devices back, so the gate must be
/// reentrant within one async flow instead of deadlocking on itself.
/// </summary>
internal sealed class DeviceOperationGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    private static readonly AsyncLocal<DeviceOperationGate?> Held = new();
    private static readonly AsyncLocal<int> Depth = new();

    internal int CurrentCount => _semaphore.CurrentCount;

    internal async Task WaitAsync(CancellationToken cancellationToken = default)
    {
        if (ReferenceEquals(Held.Value, this))
        {
            Depth.Value++;
            return;
        }

        await _semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        Held.Value = this;
        Depth.Value = 1;
    }

    internal bool Wait(int millisecondsTimeout)
    {
        if (ReferenceEquals(Held.Value, this))
        {
            Depth.Value++;
            return true;
        }

        if (!_semaphore.Wait(millisecondsTimeout)) return false;
        Held.Value = this;
        Depth.Value = 1;
        return true;
    }

    internal void Release()
    {
        if (!ReferenceEquals(Held.Value, this))
            throw new InvalidOperationException("The current flow does not hold the device operation gate.");
        if (--Depth.Value > 0) return;
        Held.Value = null;
        _semaphore.Release();
    }
}
