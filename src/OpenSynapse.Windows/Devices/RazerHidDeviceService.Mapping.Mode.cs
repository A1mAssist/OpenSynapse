using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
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
    private readonly ConcurrentDictionary<string, MappingModeState> _mappingModes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _mappingModeRestorePending =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly AsyncLocal<Dictionary<string, bool>?> _mouseMappingAccess = new();

    private bool? CurrentMouseMappingAccess(RazerHidDeviceConnection connection) =>
        _mouseMappingAccess.Value?.TryGetValue(connection.InstanceId, out var forWrite) == true
            ? forWrite : null;

    private Dictionary<string, bool>? EnterMouseMappingAccess(
        RazerHidDeviceConnection connection, bool forWrite)
    {
        var previous = _mouseMappingAccess.Value;
        var next = previous is null
            ? new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, bool>(previous, StringComparer.OrdinalIgnoreCase);
        next[connection.InstanceId] = forWrite;
        _mouseMappingAccess.Value = next;
        return previous;
    }

    private sealed class MappingModeState
    {
        internal readonly SemaphoreSlim Transition = new(1, 1);
        internal int Users;
        internal (bool Restore, bool Verify) OnExit;

        private readonly object _sync = new();
        private bool _forWrite;
        private int _reservations;
        private TaskCompletionSource? _drained;

        internal async ValueTask<IDisposable> ReserveAsync(bool forWrite, CancellationToken token)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                Task wait;
                lock (_sync)
                {
                    if (_reservations == 0 || _forWrite == forWrite)
                    {
                        _forWrite = forWrite;
                        _reservations++;
                        return new Reservation(this);
                    }

                    _drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
                    wait = _drained.Task;
                }
                await wait.WaitAsync(token).ConfigureAwait(false);
            }
        }

        private void Release()
        {
            lock (_sync)
            {
                if (--_reservations != 0) return;
                _drained?.SetResult();
                _drained = null;
            }
        }

        private sealed class Reservation(MappingModeState mode) : IDisposable
        {
            public void Dispose() => mode.Release();
        }
    }

    // Reserve before any enclosing device transaction. The read page needs that transaction
    // again for its next row. Only the actual mapping writers switch and restore hardware mode.
    internal async ValueTask<IDisposable?> ReserveMouseMappingAccessAsync(
        RazerHidDeviceConnection connection, bool forWrite, CancellationToken cancellationToken)
    {
        if (connection.Definition.Category != DeviceCategory.Mouse || !RequiresMappingDriverMode(connection))
            return null;

        var inherited = CurrentMouseMappingAccess(connection);
        if (forWrite && inherited == false)
            throw new InvalidOperationException(
                "A mouse mapping read session cannot write mappings; start a write session instead.");

        var mode = _mappingModes.GetOrAdd(connection.InstanceId, static _ => new MappingModeState());
        return await mode.ReserveAsync(inherited ?? forWrite, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Groups mapping operations so any required driver-mode switch happens once.
    /// Mouse reads preserve the current mode; only their writes need the switch.
    /// </summary>
    public Task RunMappingModeSessionAsync(
        RazerHidDeviceConnection connection,
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default,
        bool forWrite = false,
        bool pinMappingSlot = false) =>
        RunMappingModeSessionAsync(connection, action, cancellationToken, forWrite, pinMappingSlot, null);

    internal async Task RunMappingModeSessionAsync(RazerHidDeviceConnection connection, Func<CancellationToken, Task> action,
        CancellationToken cancellationToken, bool forWrite, bool pinMappingSlot, Action? beforeSwitch)
    {
        ArgumentNullException.ThrowIfNull(action);
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(
            connection.Definition.ProductId, connection.InstanceId);
        if (UsesHostKeypadMapping(connection) || RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null)
        {
            await action(cancellationToken).ConfigureAwait(true);
            return;
        }

        var context = SynchronizationContext.Current;
        using var access = await ReserveMouseMappingAccessAsync(connection, forWrite, cancellationToken)
            .ConfigureAwait(false);
        var previousAccess = access is not null
            ? EnterMouseMappingAccess(connection, CurrentMouseMappingAccess(connection) ?? forWrite)
            : _mouseMappingAccess.Value;
        var depth = _mappingModeSessions.AddOrUpdate(
            connection.InstanceId, 1, static (_, value) => value + 1);
        // 02CF answers OBM reads only in normal mode and needs a blind switch for writes.
        var normalModeRead = !forWrite && connection.Definition.ProductId == 0x02CF;
        MappingSlotPin slotPin = default;
        Exception? failure = null;
        Exception? restoreFailure = null;
        try
        {
            if (forWrite && (connection.Definition.Category == DeviceCategory.Mouse || pinMappingSlot))
                slotPin = await PinMappingSlotAsync(connection, cancellationToken).ConfigureAwait(false);
            if (connection.Definition.Category == DeviceCategory.Mouse ? forWrite : !normalModeRead)
            {
                await WithMappingModeAsync(
                    connection,
                    () => RunOnContextAsync(context, () => action(cancellationToken)),
                    cancellationToken, bypassSession: true, beforeSwitch: beforeSwitch).ConfigureAwait(false);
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
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            restoreFailure = await ReleaseMappingSlotAsync(connection, slotPin, failure)
                .ConfigureAwait(false);
            _mouseMappingAccess.Value = previousAccess;
            if (_mappingModeSessions.AddOrUpdate(
                    connection.InstanceId, 0, static (_, value) => value - 1) == 0 &&
                _mappingModeSessions.TryRemove(KeyValuePair.Create(connection.InstanceId, 0)))
            {
                _mappingProfileReadUnavailable.TryRemove(connection.InstanceId, out _);
            }
        }
        if (restoreFailure is not null)
        {
            ExceptionDispatchInfo.Capture(restoreFailure).Throw();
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

    // Some OBM devices reject all mapping reads in normal mode. Restore it after the last user.
    private async Task WithMappingModeAsync(
        RazerHidDeviceConnection connection,
        Func<Task> action,
        CancellationToken cancellationToken,
        bool bypassSession = false, Action? beforeSwitch = null) =>
        await WithMappingModeAsync(connection, async () =>
        {
            await action().ConfigureAwait(false);
            return true;
        }, cancellationToken, bypassSession, beforeSwitch: beforeSwitch).ConfigureAwait(false);

    private async Task<T> WithMappingModeAsync<T>(
        RazerHidDeviceConnection connection,
        Func<Task<T>> action,
        CancellationToken cancellationToken,
        bool bypassSession = false,
        bool forWrite = true, Action? beforeSwitch = null)
    {
        if (UsesHostKeypadMapping(connection) || RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null)
            return await action().ConfigureAwait(false);

        if (!RequiresMappingDriverMode(connection) || _mappingModeUnavailable.ContainsKey(connection.InstanceId))
        {
            return await WithKeypadKeymapAsync(connection, action, cancellationToken).ConfigureAwait(false);
        }

        if (connection.Definition.Category == DeviceCategory.Mouse)
        {
            return forWrite
                ? await WithSharedMappingModeAsync(connection, action, cancellationToken).ConfigureAwait(false)
                : await action().ConfigureAwait(false);
        }

        // 02CF's normal-mode page session supplies the mode for its individual rows.
        if (!bypassSession && connection.Definition.ProductId == 0x02CF &&
            _mappingModeSessions.ContainsKey(connection.InstanceId))
        {
            return await WithKeypadKeymapAsync(connection, action, cancellationToken).ConfigureAwait(false);
        }

        return await WithSharedMappingModeAsync(connection,
            () => WithKeypadKeymapAsync(connection, action, cancellationToken), cancellationToken, beforeSwitch)
            .ConfigureAwait(false);
    }

    private async Task<T> WithSharedMappingModeAsync<T>(
        RazerHidDeviceConnection connection, Func<Task<T>> action, CancellationToken cancellationToken, Action? beforeSwitch = null)
    {
        var mode = _mappingModes.GetOrAdd(connection.InstanceId, static _ => new MappingModeState());
        // Wait for entry before sharing the mode, and restore only after the last operation.
        await mode.Transition.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (mode.Users == 0)
                mode.OnExit = await EnterMappingDriverModeAsync(connection, cancellationToken, beforeSwitch).ConfigureAwait(false);
            mode.Users++;
        }
        finally { mode.Transition.Release(); }

        try
        {
            return await action().ConfigureAwait(false);
        }
        finally
        {
            await mode.Transition.WaitAsync().ConfigureAwait(false);
            try
            {
                if (--mode.Users == 0)
                    await RestoreMappingDeviceModeAsync(connection, mode.OnExit).ConfigureAwait(false);
            }
            finally { mode.Transition.Release(); }
        }
    }

    private async Task<(bool Restore, bool Verify)> EnterMappingDriverModeAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken, Action? beforeSwitch)
    {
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
                    return default;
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
        // The mode read may have spent its entire retry budget waiting on firmware.
        if (switched) beforeSwitch?.Invoke();
        // A device left in driver mode by an earlier crash must be restored, but a
        // mode the private-key runtime is holding must stay in driver mode.
        var onExit = (Restore: switched || original == RazerHidStandardProtocol.DriverDeviceMode, Verify: !blind);
        if (onExit.Restore)
        {
            RememberKeyboardMode(connection);
        }

        if (switched)
        {
            try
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
            catch
            {
                // The device may have switched before its write or read-back failed.
                await RestoreMappingDeviceModeAsync(connection, onExit).ConfigureAwait(false);
                throw;
            }
        }

        return onExit;
    }

    private async Task RestoreMappingDeviceModeAsync(
        RazerHidDeviceConnection connection, (bool Restore, bool Verify) onExit)
    {
        if (!onExit.Restore || RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId))
        {
            ForgetKeyboardMode(connection);
            return;
        }

        var restored = false;
        try
        {
            restored = await TryRestoreNormalModeAsync(
                connection, onExit.Verify, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping device mode restore failed: {exception.Message}");
        }

        if (restored)
        {
            ForgetKeyboardMode(connection);
            return;
        }

        // Keep the marker for the next refresh/startup: a blind keyboard cannot be
        // repaired by reading 00:84 after a lost normal-mode write.
        _mappingModeRestorePending[connection.InstanceId] = true;
        WriteDiagnostic(connection.Definition.ProductId,
            "mapping device mode restore failed after retries; keeping the keyboard recovery marker");
    }

    private async Task<bool> SetMappingDeviceModeAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken,
        bool verify = true,
        byte parameter = RazerHidStandardProtocol.NoStore,
        bool timeoutIsSuccess = true)
    {
        var request = RazerHidStandardProtocol.SetDeviceMode(connection.Definition, mode, parameter);
        WriteDiagnostic(connection.Definition.ProductId, $"mapping device mode 0x{mode:X2} sending");
        var writeFailed = false;
        try
        {
            await ExecuteWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
            WriteDiagnostic(connection.Definition.ProductId, $"mapping device mode 0x{mode:X2} acknowledged");
        }
        catch (Exception exception) when (exception is RazerDeviceTimeoutException or NotSupportedException)
        {
            writeFailed = true;
            // Some firmware applies driver mode without acknowledging 00:04; Synapse
            // ignores the same timeout. The read-back decides whether it took. A firmware
            // that rejects 00:04 still gets the mapping attempt in its current mode.
        }

        if (!verify)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping device mode 0x{mode:X2} requested without read-back");
            return !writeFailed || timeoutIsSuccess;
        }

        var after = await ReadMappingDeviceModeAsync(connection, cancellationToken).ConfigureAwait(false);
        WriteDiagnostic(connection.Definition.ProductId,
            $"mapping device mode 0x{mode:X2} requested, now 0x{after:X2}");
        return after == mode;
    }

    private async Task<bool> TryRestoreNormalModeAsync(
        RazerHidDeviceConnection connection,
        bool verify,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                if (await SetMappingDeviceModeAsync(
                        connection, RazerHidStandardProtocol.NormalDeviceMode,
                        cancellationToken, verify: verify, timeoutIsSuccess: false)
                        .ConfigureAwait(false))
                {
                    if (attempt > 1)
                    {
                        WriteDiagnostic(connection.Definition.ProductId,
                            $"mapping device mode normal restored on attempt {attempt}");
                    }

                    return true;
                }
            }
            catch (Exception exception) when (
                exception is not OperationCanceledException &&
                exception is RazerDeviceTimeoutException or RazerCommandRejectedException or
                    RazerReportMismatchException or NotSupportedException or
                    InvalidOperationException or IOException or InvalidDataException or
                    System.ComponentModel.Win32Exception)
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"mapping device mode normal restore attempt {attempt} failed: {exception.Message}");
            }

            if (attempt < 3)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return false;
    }

    private async Task<bool> RestoreBlindKeyboardNormalModeAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        var restored = await TryRestoreNormalModeAsync(
            connection, verify: false, cancellationToken).ConfigureAwait(false);
        if (restored)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"keyboard normal mode restored blind for 1532:{connection.Definition.ProductId:X4}");
            ForgetKeyboardMode(connection);
            return true;
        }

        _mappingModeRestorePending[connection.InstanceId] = true;
        WriteDiagnostic(connection.Definition.ProductId,
            "keyboard normal mode blind restore failed; keeping the recovery marker");
        return false;
    }

    private void RememberKeyboardMode(RazerHidDeviceConnection connection)
    {
        if (connection.Definition.Category != DeviceCategory.Keyboard ||
            RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId))
        {
            return;
        }

        try
        {
            _keyboardModeStore?.Save(
                connection.Definition.ProductId, RazerHidStandardProtocol.NormalDeviceMode);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"keyboard mapping mode recovery marker could not be saved: {exception.Message}");
        }
    }

    private void ForgetKeyboardMode(RazerHidDeviceConnection connection)
    {
        if (connection.Definition.Category != DeviceCategory.Keyboard)
        {
            return;
        }

        _mappingModeRestorePending.TryRemove(connection.InstanceId, out _);
        try
        {
            _keyboardModeStore?.Remove(connection.Definition.ProductId);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"keyboard mapping mode recovery marker could not be cleared: {exception.Message}");
        }
    }

    private async Task<byte> ReadMappingDeviceModeAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken) =>
        RazerHidStandardProtocol.ParseDeviceMode(await ExecuteAsync(connection,
            RazerHidStandardProtocol.GetDeviceMode(connection.Definition), cancellationToken)
            .ConfigureAwait(false));
}
