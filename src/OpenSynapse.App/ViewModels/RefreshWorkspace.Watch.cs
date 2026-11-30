using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RefreshWorkspace
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _watchDispatcher =
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private HashSet<string>? _lastAvailableDeviceIds;
    private HashSet<string>? _lastReadyRazerHidIds;

    public async Task RunDeviceWatchLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                var active = Volatile.Read(ref _deviceWatchActive) != 0 && IsDisplayAvailable;
                // Keep a slow heartbeat while the window is hidden: a mouse that slept
                // or re-paired loses driver mode, and only this loop re-arms it.
                var interval = active
                    ? LiteModePolicy.DeviceReadoutInterval(_liteMode)
                    : TimeSpan.FromSeconds(10);
                await _deviceWatchSignal.WaitAsync(interval, cancellationToken)
                    .ConfigureAwait(false);
                // The refresh pass owns observable collections and view-model
                // properties throughout; marshal the pass as a unit instead of
                // letting any continuation touch them from the worker thread.
                await RunOnUiAsync(() => RunDeviceWatchPassAsync(cancellationToken))
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunDeviceWatchPassAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!IsDisplayAvailable) return;
            var active = Volatile.Read(ref _deviceWatchActive) != 0;
            var powerState = _currentPowerSource();
            var readyRazerHidIds = CaptureReadyRazerHidIds();
            var availableDevices = CaptureAvailableDeviceIds(readyRazerHidIds);
            var deviceReturned = _lastAvailableDeviceIds is { } previous &&
                availableDevices.Any(id => !previous.Contains(id));
            // A sleeping Viper can keep its descriptor marked Available while the
            // HID connection itself goes away. Track readiness separately so the
            // wake-up still applies the profile instead of falling through.
            var razerHidReturned = _lastReadyRazerHidIds is { } previousHid &&
                readyRazerHidIds.Any(id => !previousHid.Contains(id));
            var profileChanged = deviceReturned || razerHidReturned;
            _lastAvailableDeviceIds = availableDevices;
            _lastReadyRazerHidIds = readyRazerHidIds;
            if (active || Profile.ApplicationBindings.Count > 0 || profileChanged)
            {
                var executablePath = _activeApplicationProvider.ExecutablePath;
                await SwitchDeviceProfilesAsync(executablePath, cancellationToken);
            }

            // Discovery is event-driven: startup, device notifications, resume,
            // and explicit refresh requests set this flag. A request arriving
            // during a scan remains queued for the next loop iteration.
            var refreshRequested = Interlocked.Exchange(ref _deviceRefreshRequested, 0) != 0;
            if (!IsDisplayAvailable)
            {
                if (refreshRequested || profileChanged)
                {
                    Interlocked.Exchange(ref _deviceRefreshRequested, 1);
                }
                return;
            }

            var powerChanged = _lastPowerState != powerState;
            var displayProfileRequested =
                Interlocked.Exchange(ref _displayProfileApplyRequested, 0) != 0;
            if (refreshRequested || powerChanged || profileChanged || displayProfileRequested)
            {
                if (refreshRequested)
                {
                    _diagnosticLog.TryWrite(
                        "device-watch",
                        $"discovery requested ({Volatile.Read(ref _deviceRefreshReason)})");
                }
                // Discovery is Win32 enumeration and does not touch the bound
                // collections; keep it off the UI thread and resume here for the
                // refresh pass, which does update them.
                var snapshot = refreshRequested
                    ? await Task.Run(
                        () => _discovery.DiscoverAsync(cancellationToken).AsTask(),
                        cancellationToken)
                    : new DeviceSnapshot(ActiveDescriptors, DateTimeOffset.UtcNow);
                await RefreshDevicesCoreAsync(
                    snapshot,
                    cancellationToken,
                    applyDisplayProfile: powerChanged || profileChanged || displayProfileRequested);
            }
            else
            {
                // Nothing asked for a rescan, but the readouts on the device page are
                // live numbers such as fan speed, so they still need a periodic read.
                // Calibration recovery has its own slow, page-independent pass below.
                if (active)
                {
                    await _pollHeadsetPower(cancellationToken);
                }
                await RefreshDeviceReadoutsAsync(cancellationToken);
                await _razerHid.KeepAliveDriverModeAsync(cancellationToken);
            }
            await MaintainSurfaceCalibrationsAsync(cancellationToken);
            if (await _razerHid.RefreshBatteriesAsync(cancellationToken))
            {
                _razerHid.InvalidateUnresolvedEndpointCache();
                RequestDeviceRefresh("battery-wake");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("device-watch", exception.ToString());
            _setDeviceQueryError(AppStrings.FormatText("DeviceWatchError", exception.Message));
        }
    }

    private HashSet<string> CaptureAvailableDeviceIds(IEnumerable<string>? readyRazerHidIds = null) =>
        ActiveDescriptors
            .Where(device =>
                device.Access == DeviceAccessState.Available &&
                !string.IsNullOrWhiteSpace(device.Id))
            .Select(device => device.Id)
            .Concat(readyRazerHidIds ?? CaptureReadyRazerHidIds())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private HashSet<string> CaptureReadyRazerHidIds() =>
        _razerHid.CurrentConnections
            .Where(connection => connection.IsReady)
            .Select(connection => connection.InstanceId)
            .Where(instanceId => !string.IsNullOrWhiteSpace(instanceId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private Task RunOnUiAsync(Func<Task> action)
    {
        if (_watchDispatcher is null || _watchDispatcher.HasThreadAccess)
        {
            return action();
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_watchDispatcher.TryEnqueue(async () =>
            {
                try
                {
                    await action();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            }))
        {
            completion.TrySetException(
                new InvalidOperationException("The device watch dispatcher is unavailable."));
        }

        return completion.Task;
    }

    public async Task RunBladeTouchpadWatchLoopAsync(CancellationToken cancellationToken)
    {
        if (_liteMode)
        {
            return;
        }

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                // Mirror the OS touchpad state onto the EC here every second. The write
                // itself is gated in ApplyTouchpadState, so this is one registry read
                // unless a boot-time write still needs retrying.
                try
                {
                    RefreshBladeTouchpadState();
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _diagnosticLog.TryWrite(
                        "blade-touchpad",
                        $"touchpad state refresh failed: {exception}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void RefreshBladeTouchpadState()
    {
        if (ActiveDescriptors.Any(device =>
                DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
                device.Access == DeviceAccessState.Available))
        {
            _blade.RefreshTouchpadState();
        }
    }
}
