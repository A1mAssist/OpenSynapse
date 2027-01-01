using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.App.Runtime;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RefreshWorkspace
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueue? _watchDispatcher =
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private HashSet<string>? _lastAvailableDeviceIds;
    private HashSet<string>? _lastReadyRazerHidIds;

    internal bool CanReadTelemetry => IsDisplayAvailable && !IsDeviceIoPaused && Volatile.Read(ref _sessionLocked) == 0;

    internal void NotifyDeviceIoPauseChanged()
    {
        Interlocked.Increment(ref _deviceIoWakeEpoch);
        _readout.CancelPoll();
        if (CanReadTelemetry) RequestDeviceReadout();
    }

    private static bool IsReadoutFailure(Exception exception) =>
        IsExpectedRuntimeException(exception) || exception is TimeoutException or InvalidDataException;

    // Callers hold the operation gate through publication.
    private async Task<RazerDeviceTelemetry?> ReadTelemetryAsync(
        CancellationToken token, bool requireFull, bool allowCached = true, DeviceReadoutSchedule.Poll poll = default)
    {
        var devices = PeripheralDescriptors.ToArray();
        var readLighting = IsDisplayAvailable;
        var retry = !requireFull && _deviceQueryStatus.ShouldRetryFullRead(Environment.TickCount64);
        var kind = DeviceReadoutKind.Skip;
        var started = 0L;
        RazerDeviceTelemetry? snapshot = null;
        RazerDeviceLiveTelemetry? live = null;
        bool AcceptRead()
        {
            if (!requireFull && !_readout.AcceptPoll(poll, kind, Volatile.Read(ref _deviceIoWakeEpoch), CanReadTelemetry))
                return false;
            if (kind == DeviceReadoutKind.Full) _deviceQueryStatus.FullReadStarted(started);
            return true;
        }
        try
        {
            await Task.Run(async () =>
            {
                started = Environment.TickCount64;
                var available = requireFull ? CanReadTelemetry :
                    _readout.IsCurrent(poll, Volatile.Read(ref _deviceIoWakeEpoch), CanReadTelemetry);
                kind = _readout.BeginRead(devices, started, readLighting && available, requireFull, retry, token);
                if (kind == DeviceReadoutKind.Full)
                    snapshot = await _deviceTelemetryReader.ReadAsync(devices, token, readLighting);
                else if (kind == DeviceReadoutKind.Live)
                    live = await _deviceTelemetryReader.ReadLiveAsync(
                        devices, token, readLighting, readBladeSettings: _readout.TakeBladeSettings(started));
            }, token);
        }
        catch (Exception exception) when (kind != DeviceReadoutKind.Skip)
        {
            var accepted = AcceptRead();
            if (!requireFull && !accepted && exception is OperationCanceledException) return null;
            if (requireFull || !IsReadoutFailure(exception)) throw;
            if (!accepted) return null;
            _deviceQueryStatus.TelemetryReadCompleted([RuntimeErrors.Format(exception)], kind == DeviceReadoutKind.Full);
            UpdateDeviceQueryError();
            throw;
        }
        if (kind == DeviceReadoutKind.Skip || !AcceptRead()) return null;

        if (snapshot is not null)
        {
            if (allowCached) snapshot = MergeReadoutTelemetry(snapshot);
            LastTelemetry = snapshot;
            _deviceQueryStatus.TelemetryReadCompleted(snapshot.Errors, fullRead: true);
            _applyDeviceTelemetry(snapshot);
        }
        else if (live is not null)
        {
            _deviceQueryStatus.TelemetryReadCompleted(live.Errors, fullRead: false,
                confirmedFanMode: live.BladeFanMode is not null || live.BladeFanModeRaw is not null,
                confirmedPerformanceMode: live.BladePerformanceMode is not null);
            _blade.ApplyLiveTelemetry(live);
            if (DiagnosticsRebuildEnabled) _diagnostics.UpdateLiveTelemetry(devices, live, _deviceQueryStatus);
            if (live.BladeSupport is { } support && LastTelemetry is { } previous &&
                support != previous.BladeSupport && support.Matches(previous.BladeSupport?.Device))
            {
                LastTelemetry = RazerDeviceTelemetryMerge.ApplyBladeSupport(previous, support);
                if (previous.BladeAdapterPower is not null && LastTelemetry.BladeAdapterPower is null) RequestPowerSourceRefresh();
            }
            if (live.BladeSettings?.AdapterPower is { } adapter) UpdateAdapterPower(adapter);
        }
        if (!requireFull) UpdateDeviceQueryError();
        return snapshot;
    }

    // A dock can swap supplies without changing the Windows AC bit.
    internal void UpdateAdapterPower(BladeAdapterPowerSnapshot? adapter)
    {
        if (LastTelemetry is not { } current || adapter == current.BladeAdapterPower) return;
        LastTelemetry = current with { BladeAdapterPower = adapter };
        var ac = _powerSourceProvider.IsPluggedIn;
        if (adapter is not null && PowerSourceResolver.ResolveEvidence(ac, adapter) !=
            PowerSourceResolver.ResolveEvidence(ac, current.BladeAdapterPower)) RequestPowerSourceRefresh();
    }

    private async Task RearmPeripheralLightingAsync(CancellationToken cancellationToken)
    {
        if (!IsDisplayAvailable)
        {
            Interlocked.Exchange(ref _peripheralWakeRequested, 1);
            return;
        }

        // Wireless keyboards can stay Connection.IsReady while the firmware drops
        // custom frames, and a linked mouse reconnects with the same endpoint key.
        // Forget both the one-shot restore and the frame dedup state before the
        // normal discovery pass replays configured lighting.
        _razerHid.InvalidateInitialLightingRestore();
        _razerHid.RearmSoftwareLighting();
        if (RearmStudioLighting is { } rearm)
        {
            try
            {
                await rearm().ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
            {
                _diagnosticLog.TryWrite("device-watch", $"lighting rearm failed: {exception.Message}");
            }
        }
        _diagnosticLog.TryWrite("device-watch", "peripheral lighting rearmed after wake");
    }

    public async Task RunDeviceWatchLoopAsync(CancellationToken cancellationToken)
    {
        var startupRecovery = new StartupDeviceRecovery(DateTimeOffset.UtcNow);
        try
        {
            while (true)
            {
                var active = Volatile.Read(ref _deviceWatchActive) != 0 && IsDisplayAvailable;
                // Keep a slow heartbeat while the window is hidden: a mouse that slept
                // or re-paired loses driver mode, and only this loop re-arms it.
                var interval = _razerHid.IsDeviceIoPaused
                    ? TimeSpan.FromSeconds(5)
                    : active
                        ? LiteModePolicy.DeviceReadoutInterval(_liteMode)
                        : TimeSpan.FromSeconds(10);
                var delay = _readout.PollDelay(Environment.TickCount64, interval);
                if (IsDisplayAvailable && startupRecovery.GetDelay(DateTimeOffset.UtcNow) is { } retryDelay &&
                    retryDelay < delay)
                    delay = retryDelay;
                await _deviceWatchSignal.WaitAsync(delay, cancellationToken)
                    .ConfigureAwait(false);
                // The refresh pass owns observable collections and view-model
                // properties throughout; marshal the pass as a unit instead of
                // letting any continuation touch them from the worker thread.
                await RunOnUiAsync(async () =>
                {
                    var retryStartup = IsDisplayAvailable && startupRecovery.TryRetry(
                        DateTimeOffset.UtcNow, StartupDiscoveryPending, PackMice?.IsScanning == true);
                    if (retryStartup)
                    {
                        WindowsHidDiscovery.InvalidateInterfaceCache();
                        _razerHid.InvalidateUnresolvedEndpointCache();
                        _razerHid.InvalidateKeyboardMappingReplay();
                        Volatile.Write(ref _deviceRefreshReason, $"startup-recovery-{startupRecovery.Attempts}");
                        Interlocked.Exchange(ref _deviceRefreshRequested, 1);
                    }
                    var poll = _readout.TakePoll(Environment.TickCount64, interval);
                    try
                    {
                        await RunDeviceWatchPassAsync(poll, cancellationToken);
                    }
                    finally
                    {
                        if (poll) _readout.PollCompleted(Environment.TickCount64);
                        if (retryStartup)
                        {
                            startupRecovery.CompleteAttempt(DateTimeOffset.UtcNow, StartupDiscoveryPending);
                            if (StartupDiscoveryPending && startupRecovery.GetDelay(DateTimeOffset.UtcNow) is null)
                                _diagnosticLog.TryWrite("device-watch",
                                    "startup recovery exhausted after three retries; waiting for a device change or manual refresh");
                        }
                    }
                })
                    .ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task RunDeviceWatchPassAsync(bool poll, CancellationToken cancellationToken)
    {
        try
        {
            // This policy must run even after the two-minute peripheral I/O pause,
            // otherwise longer lighting timeouts and display-off preferences never fire.
            await EvaluateMouseLightingPowerAsync(cancellationToken);
            if (!IsDisplayAvailable)
            {
                if (!_razerHid.IsDeviceIoPaused)
                {
                    await _razerHid.PauseDeviceIoAsync(cancellationToken).ConfigureAwait(false);
                }
                return;
            }

            // Power changes must still be observed while peripheral I/O is paused for
            // idle or a locked session. Apply the internal display profile immediately;
            // keep the profile-apply request queued until peripheral I/O resumes.
            var powerState = _currentPowerSource();
            var powerChanged = _lastPowerState != powerState;
            if (powerChanged)
            {
                var previousPowerState = _lastPowerState?.ToString() ?? "Unknown";
                Interlocked.Exchange(ref _displayProfileApplyRequested, 1);
                _notifyPropertyChanged(nameof(MainViewModel.ActivePowerSourceText));
                _diagnosticLog.TryWrite(
                    "power-source",
                    $"source changed: {previousPowerState} -> {powerState}");
            }
            if (_lastDisplayPowerState != powerState)
            {
                _lastDisplayPowerState = powerState;
                if (!_liteMode)
                    await _display.RefreshInternalDisplayAsync(
                        powerState, applyProfile: true, cancellationToken);
            }

            if (await UpdateDeviceIoPauseAsync(cancellationToken)) return;
            var active = Volatile.Read(ref _deviceWatchActive) != 0;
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
            var executablePath = _activeApplicationProvider.ExecutablePath;
            await SwitchDeviceProfilesAsync(executablePath, cancellationToken);
            await _razerHid.EvaluateHapticBrowserModesAsync(force: false, cancellationToken);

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
                    applyDisplayProfile: powerChanged || profileChanged || displayProfileRequested,
                    discoveryPerformed: refreshRequested);
            }
            else if (poll)
            {
                // Nothing asked for a rescan, but the readouts on the device page are
                // live numbers such as fan speed, so they still need a periodic read.
                // Calibration recovery has its own slow, page-independent pass below.
                await RestorePendingLightingAsync(cancellationToken);
                if (active) await _pollHeadsetPower(cancellationToken);
                else if (_accessories is not null) await _accessories.PollHeadsetPowerAsync(cancellationToken, thxOnly: true);
                await RefreshDeviceReadoutsAsync(cancellationToken);
                if (_accessories is not null)
                {
                    await _accessories.RefreshKeyboardStatesAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
                await _razerHid.KeepAliveDriverModeAsync(cancellationToken);
            }
            // A cold-start wireless wake can replace an unresolved connection during
            // discovery. Replay against that new connection, not the sleeping snapshot.
            if (Interlocked.Exchange(ref _peripheralWakeRequested, 0) != 0)
            {
                await RearmPeripheralLightingAsync(cancellationToken);
            }
            await MaintainSurfaceCalibrationsAsync(cancellationToken);
            var linkedDeviceReturned = await _razerHid.RefreshLinkedDevicesAsync(cancellationToken);
            if (await _razerHid.RefreshBatteriesAsync(cancellationToken) || linkedDeviceReturned)
            {
                _razerHid.InvalidateUnresolvedEndpointCache();
                if (linkedDeviceReturned) _razerHid.InvalidateKeyboardMappingReplay();
                RequestDeviceRefresh(linkedDeviceReturned ? "wireless-wake" : "battery-wake");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("device-watch", exception.ToString());
            try
            {
                await RunOnUiAsync(() =>
                {
                    _setDeviceQueryError(AppStrings.FormatText("DeviceWatchError", exception.Message));
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
            }
            catch (Exception reportException)
            {
                _diagnosticLog.TryWrite("device-watch", $"status update failed: {reportException.Message}");
            }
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

    private PeriodicTimer? _touchpadTimer;
    private TimeSpan TouchpadWatchInterval => ActiveDescriptors.Any(device =>
        DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) && device.Access == DeviceAccessState.Available)
        ? TimeSpan.FromSeconds(1) : Timeout.InfiniteTimeSpan;

    public async Task RunBladeTouchpadWatchLoopAsync(CancellationToken cancellationToken)
    {
        if (_liteMode) return;
        using var timer = new PeriodicTimer(TouchpadWatchInterval);
        _touchpadTimer = timer;
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                if (!CanReadTelemetry || timer.Period == Timeout.InfiniteTimeSpan) continue;
                try
                {
                    _blade.RefreshTouchpadState();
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
        finally
        {
            _touchpadTimer = null;
        }
    }
}
