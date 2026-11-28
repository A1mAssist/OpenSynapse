using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // A page read/apply enters and exits on the UI thread; WinUI does not always
    // flow AsyncLocal through its continuations, so the session has to live on
    // the service keyed by device instead of on the execution context.
    private readonly ConcurrentDictionary<string, int> _mappingModeSessions =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Switches to driver mode once for a whole mapping page read or write. Without this
    /// scope every row toggles the firmware mode twice, which makes the wheel click and
    /// turns a 13-row refresh into dozens of mode changes.
    /// </summary>
    public async Task RunMappingModeSessionAsync(
        RazerHidDeviceConnection connection,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default,
        bool forWrite = false)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (UsesHostKeypadMapping(connection))
        {
            await action(cancellationToken).ConfigureAwait(true);
            return;
        }

        var context = SynchronizationContext.Current;
        var depth = _mappingModeSessions.AddOrUpdate(
            connection.InstanceId, 1, static (_, value) => value + 1);
        // 02CF rejects the 00:84 mode read but still answers its OBM tables in
        // normal mode. Switching it to driver mode makes the page read fail;
        // writes keep the blind switch below.
        var normalModeRead = !forWrite && connection.Definition.ProductId == 0x02CF;
        try
        {
            if (depth == 1 && !normalModeRead)
            {
                await WithMappingModeAsync(
                    connection,
                    async () => await RunOnContextAsync(context, () => action(cancellationToken))
                        .ConfigureAwait(false),
                    cancellationToken,
                    bypassSession: true)
                    .ConfigureAwait(false);
            }
            else
            {
                // 02CF cannot report its mode, so an interrupted save can leave it in
                // driver mode and every OBM read then fails until the app restarts.
                // Put it back blind before a read unless the private-key runtime owns it.
                if (depth == 1 && normalModeRead &&
                    !RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId))
                {
                    try
                    {
                        await SetMappingDeviceModeAsync(
                            connection, RazerHidStandardProtocol.NormalDeviceMode,
                            cancellationToken, verify: false)
                            .ConfigureAwait(false);
                    }
                    catch (Exception exception) when (
                        exception is InvalidDataException or NotSupportedException or
                            RazerCommandRejectedException or RazerDeviceTimeoutException)
                    {
                        WriteDiagnostic(connection.Definition.ProductId,
                            $"mapping normal mode restore before read failed: {exception.Message}");
                    }
                }

                await RunOnContextAsync(context, () => action(cancellationToken))
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            if (_mappingModeSessions.AddOrUpdate(
                    connection.InstanceId, 0, static (_, value) => value - 1) == 0)
            {
                _mappingModeSessions.TryRemove(connection.InstanceId, out _);
                _mappingProfileReadUnavailable.TryRemove(connection.InstanceId, out _);
            }
        }
    }

    private static Task RunOnContextAsync(
        SynchronizationContext? context,
        Func<Task> action) =>
        RunOnContextAsync(context, async () =>
        {
            await action().ConfigureAwait(true);
            return true;
        });

    private static async Task<T> RunOnContextAsync<T>(
        SynchronizationContext? context,
        Func<Task<T>> action)
    {
        if (context is null || SynchronizationContext.Current == context)
        {
            return await action().ConfigureAwait(true);
        }

        var completion = new TaskCompletionSource<T>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        // Some WinUI continuations drop AsyncLocal; keep the held transaction state.
        var executionContext = ExecutionContext.Capture();
        context.Post(async _ =>
        {
            try
            {
                var work = executionContext is null
                    ? action()
                    : RunInExecutionContext(executionContext, action);
                completion.TrySetResult(await work.ConfigureAwait(false));
            }
            catch (OperationCanceledException exception)
            {
                completion.TrySetCanceled(exception.CancellationToken);
            }
            catch (Exception exception)
            {
                completion.TrySetException(exception);
            }
        }, null);
        return await completion.Task.ConfigureAwait(false);
    }

    private static Task<T> RunInExecutionContext<T>(
        ExecutionContext executionContext,
        Func<Task<T>> action)
    {
        Task<T>? task = null;
        ExecutionContext.Run(executionContext, _ => task = action(), null);
        return task!;
    }

    /// <summary>
    /// Some OBM devices answer status 0x05 ("command not supported in this device mode")
    /// to every OBM read until the firmware is switched to driver mode. Synapse switches
    /// mode before its mapping page and restores normal mode on unload; each operation here
    /// does the same so the keypad is never left in driver mode.
    /// </summary>
    private async Task WithMappingModeAsync(
        RazerHidDeviceConnection connection,
        Func<Task> action,
        CancellationToken cancellationToken,
        bool bypassSession = false) =>
        await WithMappingModeAsync(connection, async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        }, cancellationToken, bypassSession).ConfigureAwait(false);

    private async Task<T> WithMappingModeAsync<T>(
        RazerHidDeviceConnection connection,
        Func<Task<T>> action,
        CancellationToken cancellationToken,
        bool bypassSession = false)
    {
        if (UsesHostKeypadMapping(connection))
        {
            return await action().ConfigureAwait(false);
        }

        if (!bypassSession && _mappingModeSessions.ContainsKey(connection.InstanceId))
        {
            return await WithKeypadKeymapAsync(connection, action, cancellationToken).ConfigureAwait(false);
        }

        if (!RequiresMappingDriverMode(connection))
        {
            return await WithKeypadKeymapAsync(connection, action, cancellationToken).ConfigureAwait(false);
        }

        if (_mappingModeUnavailable.ContainsKey(connection.InstanceId))
        {
            return await WithKeypadKeymapAsync(connection, action, cancellationToken).ConfigureAwait(false);
        }

        var blind = _mappingModeBlind.ContainsKey(connection.InstanceId);
        var original = RazerHidStandardProtocol.NormalDeviceMode;
        if (!blind)
        {
            try
            {
                original = await ReadMappingDeviceModeAsync(connection, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is InvalidDataException or NotSupportedException or
                    RazerCommandRejectedException or RazerDeviceTimeoutException)
            {
                if (!UsesBlindMappingDriverMode(connection))
                {
                    // A firmware that rejects 00:84 may still answer its OBM tables in
                    // normal mode, so a mode read it does not implement must not take the
                    // whole mapping page down.
                    _mappingModeUnavailable.TryAdd(connection.InstanceId, true);
                    WriteDiagnostic(connection.Definition.ProductId,
                        $"mapping device mode unavailable: {exception.Message}");
                    return await WithKeypadKeymapAsync(connection, action, cancellationToken).ConfigureAwait(false);
                }

                // Tartarus V2 Pro and the Huntsman V3 Pro family need driver mode even when
                // their firmware does not implement the 00:84 read.
                blind = true;
                _mappingModeBlind.TryAdd(connection.InstanceId, true);
                WriteDiagnostic(connection.Definition.ProductId,
                    $"mapping device mode read unavailable; switching without read-back: {exception.Message}");
            }
        }

        var switched = blind || original == RazerHidStandardProtocol.NormalDeviceMode;
        // A device left in driver mode by an earlier crash must be restored, but a
        // mode the private-key runtime is holding must stay in driver mode.
        var restore = switched || original == RazerHidStandardProtocol.DriverDeviceMode;
        try
        {
            if (switched)
            {
                if (!await SetMappingDeviceModeAsync(
                        connection, RazerHidStandardProtocol.DriverDeviceMode, cancellationToken,
                        verify: !blind)
                        .ConfigureAwait(false))
                {
                    WriteDiagnostic(connection.Definition.ProductId,
                        "mapping driver mode did not stick; the OBM tables will likely reject with 0x05");
                }
            }

            return await WithKeypadKeymapAsync(connection, action, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Restore even if the write or its read-back fails: the firmware may
            // already be in driver mode and must not be left there.
            if (restore &&
                !RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId))
            {
                try
                {
                    await SetMappingDeviceModeAsync(
                        connection, RazerHidStandardProtocol.NormalDeviceMode, CancellationToken.None,
                        verify: !blind)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    WriteDiagnostic(connection.Definition.ProductId,
                        $"mapping device mode restore failed: {exception.Message}");
                }
            }
        }
    }

    private async Task<bool> SetMappingDeviceModeAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken,
        bool verify = true,
        byte parameter = RazerHidStandardProtocol.NoStore)
    {
        var request = RazerHidStandardProtocol.SetDeviceMode(connection.Definition, mode, parameter);
        try
        {
            await ExecuteWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RazerDeviceTimeoutException or NotSupportedException)
        {
            // Some firmware applies driver mode without acknowledging 00:04; Synapse
            // ignores the same timeout. The read-back decides whether it took. A firmware
            // that rejects 00:04 still gets the mapping attempt in its current mode.
        }

        if (!verify)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping device mode 0x{mode:X2} requested without read-back");
            return true;
        }

        var after = await ReadMappingDeviceModeAsync(connection, cancellationToken).ConfigureAwait(false);
        WriteDiagnostic(connection.Definition.ProductId,
            $"mapping device mode 0x{mode:X2} requested, now 0x{after:X2}");
        return after == mode;
    }

    private async Task<byte> ReadMappingDeviceModeAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken) =>
        RazerHidStandardProtocol.ParseDeviceMode(await ExecuteAsync(connection,
            RazerHidStandardProtocol.GetDeviceMode(connection.Definition), cancellationToken)
            .ConfigureAwait(false));
}
