using System.ComponentModel;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel : INotifyPropertyChanged
{
    internal Task SelectionRead { get; set; } = Task.CompletedTask;
    internal bool RefreshOnResume { get; set; }
    internal bool ReadingBaseline { get; private set; }
    internal void BeginSelection() => ReadingBaseline = IsReady && (_basicState is null || ReadingBaseline);
    private int _nextCard;
    private bool _slowCardsLoading;
    private HashSet<RazerHidBackendCapability>? _pendingReads;
    private bool CardReady(RazerHidBackendCapability read) => _pendingReads?.Contains(read) != true;

    public Task LoadBasicStateAsync(CancellationToken cancellationToken = default) =>
        !IsReady || RequiresRescan
            ? Task.CompletedTask
            : _service.RunExclusiveAsync(Connection, LoadBasicStateCoreAsync, cancellationToken);

    private async Task LoadBasicStateCoreAsync(CancellationToken cancellationToken)
    {
        if (!IsReady || RequiresRescan || IsBasicBusy) return;
        IsBasicBusy = true;
        NotifyDynamicSensitivityChanged();
        try
        {
            var state = await _service.ReadBasicStateAsync(Connection, cancellationToken, _unsupported);
            if (_disposed != 0 || Connection.IsDisconnected || cancellationToken.IsCancellationRequested) return;
            _basicState = state;
            if (state.UnsupportedCapabilities.Count > 0)
            {
                _unsupported.UnionWith(state.UnsupportedCapabilities);
                if (state.UnsupportedCapabilities.Contains(RazerHidBackendCapability.BrightnessRead))
                    _unsupportedBrightnessReads.Add(SelectedLightingZone);
                if (state.UnsupportedCapabilities.Contains(RazerHidBackendCapability.SensorRotationRead))
                    ClearSensorRotation();
            }
            RefreshPollingOptions();
            if (state.PollingRate is { } polling)
            {
                _pollingRecoveryRequired = false;
                SelectedPollingRate = polling;
            }
            LoadFullscreenPollingState();
            LoadInGamePollingState();
            _freshDeviceDpi = !_dpiRecoveryRequired && state is { DpiX: > 0, DpiY: > 0 } && !HasDpiDraft();
            if (state is { DpiX: { } x, DpiY: { } y } && _freshDeviceDpi)
                SetCurrentDpi(new(x, y, DpiSource.Device));
            else if (!_dpiRecoveryRequired && AcknowledgedDpi is { } dpi && !HasDpiDraft())
                SetCurrentDpi(new(dpi.X, dpi.Y, DpiSource.Acknowledged));
            if (_currentDpi is not null && (_confirmedMouseDpiStages is not null || !Has(RazerHidBackendCapability.DpiStagesRead)))
                LogDpiState();
            if (state.IdleTimeoutSeconds is { } idle) IdleTimeoutSeconds = idle;
            if (state.LowBatteryThresholdPercent is { } threshold) LowBatteryThresholdPercent = threshold;
            if (state.AutoSleepEnabled is { } autoSleep) AutoSleepEnabled = autoSleep;
            if (state.BatteryChargeLimiterEnabled is { } limiterEnabled) ChargeLimiterEnabled = limiterEnabled;
            if (state.BatteryChargeLimiterPercent is { } limiter) ChargeLimiterPercent = limiter;
            ApplyMiddlewareState(state);
            if (state.Brightness is { } brightness &&
                !UsesSoftwareBrightness &&
                SelectedLightingZone == Connection.Definition.DefaultLedZone)
            {
                _brightnessKnown = true;
                Brightness = brightness;
            }
            _wirelessIdle = state.Errors.Values.Any(RazerHidDeviceService.IsWirelessLinkDownMessage);
            ErrorText = state.Errors.Values.Any(RazerEndpointContentionException.IsLightingConflict)
                ? AppStrings.Text("RazerHidLightingContention") : string.Empty;
            if (state.Errors.Count > 0 || state.UnsupportedCapabilities.Count > 0)
            {
                // A failed optional read is a partial device, not a lost transport.
                // Keeping the connection usable avoids turning one unsupported
                // capability into a device-wide "communication interrupted" state.
                OnCapabilityChanged();
            }
            OnBasicStateChanged();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
        }
        finally
        {
            IsBasicBusy = false;
            NotifyDynamicSensitivityChanged();
        }
    }

    internal async Task LoadSelectionAsync(CancellationToken token)
    {
        // Bind the row before taking the transport. A second click can supersede even the first read.
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        if (ReadingBaseline || RefreshOnResume)
        {
            var initial = ReadingBaseline;
            ReadingBaseline = true;
            try
            {
                await LoadBasicStateAsync(token);
                token.ThrowIfCancellationRequested();
                await LoadDpiStagesAsync(token);
                token.ThrowIfCancellationRequested();
                if (initial && !HasRunningSoftwareLighting && !Connection.IsDisconnected && _disposed == 0)
                    await ApplyConfiguredLightingAsync(token);
                token.ThrowIfCancellationRequested();
                await LoadSoundbarAsync(token);
                if (RefreshOnResume) _nextCard = 0;
                RefreshOnResume = false;
            }
            finally
            {
                if (!token.IsCancellationRequested && _disposed == 0)
                {
                    if (!_wirelessIdle) _pendingReads = OptionalLoads.Select(card => card.Capability).Where(Has).ToHashSet();
                    ReadingBaseline = false;
                    NotifyStateChanged();
                }
            }
        }
        token.ThrowIfCancellationRequested();
        await LoadSlowCardsAsync(cancellationToken: token);
        token.ThrowIfCancellationRequested();
        await LoadCalibrationAsync(token);
    }

    internal async Task RefreshCardStateAsync(CancellationToken token)
    {
        await SelectionRead.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        await LoadBasicStateAsync(token);
        token.ThrowIfCancellationRequested();
        await LoadDpiStagesAsync(token);
        await LoadSlowCardsAsync(force: true, token);
        token.ThrowIfCancellationRequested();
        await LoadSoundbarAsync(token);
    }

    private static readonly (RazerHidBackendCapability Capability,
        Func<RazerHidDeviceViewModel, CancellationToken, Task> Load)[] OptionalLoads =
    [
        (RazerHidBackendCapability.OnboardProfileRead, static (vm, token) => vm.LoadOnboardProfilesAsync(token)),
        (RazerHidBackendCapability.WirelessConnectionStateRead, static (vm, token) => vm.LoadWirelessAsync(token)),
        (RazerHidBackendCapability.KnobRead, static (vm, token) => vm.LoadKnobAsync(token)),
        (RazerHidBackendCapability.GameModeRead, static (vm, token) => vm.LoadGameModeAsync(token)),
        (RazerHidBackendCapability.AnalogKeyRead, static (vm, token) => vm.LoadAnalogKeyAsync(token)),
        (RazerHidBackendCapability.ModTapRead, static (vm, token) => vm.LoadModTapAsync(token)),
        (RazerHidBackendCapability.AnalogJoystickRead, static (vm, token) => vm.LoadAnalogJoystickAsync(token)),
        (RazerHidBackendCapability.OledRead, static (vm, token) => vm.LoadOledAsync(token)),
        (RazerHidBackendCapability.HapticScrollRead, static (vm, token) => vm.LoadHapticScrollAsync(token)),
        (RazerHidBackendCapability.HapticBrowserModeRead, static (vm, token) => vm.LoadHapticBrowserSettingsAsync(token)),
        (RazerHidBackendCapability.SmartDimmingRead, static (vm, token) => vm.LoadSmartDimmingAsync(token)),
        (RazerHidBackendCapability.HyperPollingIndicatorWrite, static (vm, token) => vm.LoadHyperPollingIndicatorAsync(token)),
    ];

    internal async Task LoadSlowCardsAsync(bool force = false, CancellationToken cancellationToken = default)
    {
        if (!IsReady || RequiresRescan || _wirelessIdle || _slowCardsLoading) return;
        var activeProfile = _activeOnboardProfileKnown ? ActiveOnboardProfileId : (byte?)null;
        _slowCardsLoading = true;
        try
        {
            // Resume at the interrupted card. Replaying earlier cards would overwrite pending edits.
            if (force) _nextCard = 0;
            for (; _nextCard < OptionalLoads.Length; _nextCard++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed != 0 || Connection.IsDisconnected || RequiresRescan) return;
                var (capability, load) = OptionalLoads[_nextCard];
                if (!Has(capability) && !(capability == RazerHidBackendCapability.AnalogKeyRead &&
                    (IsSnapTapOnly || Has(RazerHidBackendCapability.AnalogKeyWrite)))) continue;
                try
                {
                    // A write must be able to interleave between cards, never within a card.
                    await _service.RunExclusiveAsync(Connection, token =>
                    {
                        token.ThrowIfCancellationRequested();
                        // Once the device gate is held, the card's own busy state protects its editor.
                        _pendingReads?.Remove(capability);
                        return load(this, token);
                    }, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception)
                {
                    if (_pendingReads?.Remove(capability) == true) NotifyStateChanged();
                }
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
        finally
        {
            _slowCardsLoading = false;
            if (activeProfile is { } previous && _activeOnboardProfileKnown && ActiveOnboardProfileId != previous)
                InvalidateMapping();
        }
    }

    /// <summary>
    /// Clears the paused-write state so a rescan can recover a device whose transport
    /// dropped. Without this the flag survives every rescan because every read path
    /// returns early while it is set.
    /// </summary>
    public void ClearRequiresRescan()
    {
        if (!RequiresRescan) return;

        RequiresRescan = false;
        Connection.ResetUnsupportedReads();
        _unsupported.Clear();
        _wirelessIdle = false;
        ErrorText = string.Empty;
        OnCapabilityChanged();
        OnBasicStateChanged();
    }

    public Task LoadAsync(CancellationToken cancellationToken = default) =>
        LoadBasicStateAsync(cancellationToken);

}
