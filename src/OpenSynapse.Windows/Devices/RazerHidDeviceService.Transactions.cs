using System.Collections.Concurrent;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> TransactionGates =
        new(StringComparer.OrdinalIgnoreCase);
    private static readonly AsyncLocal<HashSet<string>?> HeldTransactions = new();

    // A view-only tick never reserves the mouse mapping channel or waits ahead of user edits.
    internal async Task TryReadDpiAsync(RazerHidDeviceConnection connection,
        Func<CancellationToken, Task> read, CancellationToken token)
    {
        if (connection.DevicePath is not { } path || !connection.IsReady) return;
        var gate = TransactionGates.GetOrAdd(path, static _ => new SemaphoreSlim(1, 1));
        if (!gate.Wait(0)) return;
        try
        {
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(connection.Definition.ProductId, connection.InstanceId);
            await read(token);
        }
        finally { gate.Release(); }
    }

    /// <summary>
    /// Serializes a read/write sequence for one physical device. The periodic refresh,
    /// mapping reads and a user write otherwise interleave between a write and its
    /// read-back. Nested calls from the same async flow reuse the held gate.
    /// </summary>
    public Task<T> RunExclusiveAsync<T>(
        RazerHidDeviceConnection connection,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken = default) =>
        RunExclusiveCoreAsync(connection, action, cancellationToken, reserveMouseMapping: true);

    private async Task<T> RunExclusiveCoreAsync<T>(
        RazerHidDeviceConnection connection,
        Func<CancellationToken, Task<T>> action,
        CancellationToken cancellationToken,
        bool reserveMouseMapping)
    {
        RequireReady(connection);
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(
            connection.Definition.ProductId, connection.InstanceId);
        var context = SynchronizationContext.Current;
        // An outer transaction may write mappings; reserve before it can block the read page's next row.
        var forWrite = CurrentMouseMappingAccess(connection) ?? true;
        using var access = reserveMouseMapping
            ? await ReserveMouseMappingAccessAsync(connection, forWrite, cancellationToken).ConfigureAwait(false)
            : null;
        var key = string.IsNullOrWhiteSpace(connection.DevicePath)
            ? connection.InstanceId
            : connection.DevicePath!;
        var held = HeldTransactions.Value;
        if (held?.Contains(key) == true)
        {
            return await RunOnContextAsync(context, () => action(cancellationToken))
                .ConfigureAwait(false);
        }

        var gate = TransactionGates.GetOrAdd(key, static _ => new SemaphoreSlim(1, 1));
        if (!await gate.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false))
        {
            throw new RazerDeviceTimeoutException(
                "The device operation queue timed out.", retryableBusy: false);
        }

        var previous = HeldTransactions.Value;
        var next = previous is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(previous, StringComparer.OrdinalIgnoreCase);
        next.Add(key);
        HeldTransactions.Value = next;
        var previousAccess = access is not null
            ? EnterMouseMappingAccess(connection, forWrite)
            : _mouseMappingAccess.Value;
        try
        {
            return await RunOnContextAsync(context, () => action(cancellationToken))
                .ConfigureAwait(false);
        }
        finally
        {
            _mouseMappingAccess.Value = previousAccess;
            HeldTransactions.Value = previous;
            gate.Release();
        }
    }

    public Task RunExclusiveAsync(
        RazerHidDeviceConnection connection,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, async token =>
        {
            await action(token).ConfigureAwait(false);
            return true;
        }, cancellationToken);
}
