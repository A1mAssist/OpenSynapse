using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// The cooling-pad card shows the device's confirmed target, separate from the
/// editable preset speeds. Curves and profile replay also change that target.
/// </summary>
public sealed partial class RazerCoolingPadViewModel : INotifyPropertyChanged, IDisposable, IAsyncDisposable
{
    private static readonly DeviceDescriptor PadDescriptor = new(
        ProfileKey, RazerCoolingPadService.DeviceName,
        RazerCoolingPadProtocol.VendorId, RazerCoolingPadProtocol.ProductId,
        DeviceAccessState.Available, DeviceCapabilityState.PendingValidation,
        91, 1, 2, "cooling-pad", DeviceCategory.CoolingPad);

    private readonly Func<CancellationToken, Task<RazerCoolingPadService?>> _connect;
    private readonly IPerformanceMonitor? _performanceMonitor;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private RazerCoolingPadService? _service;
    private string? _fanProfileName;
    private bool _isConnected;
    private bool _isReady;
    private bool _isBusy;
    private TaskCompletionSource? _whenIdle;
    private string _deviceTargetRpmText = "--";
    private string _operationStatusText = string.Empty;
    private string _errorText = string.Empty;
    private readonly Func<BladePerformanceMode?>? _getBladePerformanceMode;
    private readonly Func<ushort>? _getBladeProductId;

    internal RazerCoolingPadViewModel(
        Func<CancellationToken, Task<RazerCoolingPadService?>> connect,
        IPerformanceMonitor? performanceMonitor = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null,
        Func<BladePerformanceMode?>? getBladePerformanceMode = null,
        Func<ushort>? getBladeProductId = null)
    {
        _connect = connect ?? throw new ArgumentNullException(nameof(connect));
        _performanceMonitor = performanceMonitor;
        _getProfile = getProfile;
        _saveProfile = saveProfileAsync;
        _getBladePerformanceMode = getBladePerformanceMode;
        _getBladeProductId = getBladeProductId;
        foreach (var point in _customCurvePoints) point.Edited = ScheduleCustomCurveEdit;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name => RazerCoolingPadService.DeviceName;
    public string CategoryText => AppStrings.Text("CoolingPadCategory");
    public string Identity => _service is null ? string.Empty : $"VID_1532 / PID_{_service.ProductId:X4}";
    public string IconGlyph => "\uE7F8";
    public string StatusText => AppStrings.Text(!IsConnected ? "CoolingPadStatusNotConnected" :
        _isPadPoweredOn ? "CoolingPadStatusConnected" : "CoolingPadStatusPoweredOff");
    public Brush StatusBrush { get; } = new SolidColorBrush(Color.FromArgb(255, 68, 214, 44));
    public int ProtocolTotalCount => 3;
    public int ProtocolAvailableCount =>
        (IsReady ? 1 : 0) +
        (_hasFixedMode ? 1 : 0) +
        (_hasLighting ? 1 : 0);
    public string CapabilityText => IsConnected
        ? AppStrings.FormatText("ProtocolAvailableCount", ProtocolAvailableCount, ProtocolTotalCount)
        : string.Empty;
    public string ErrorText => _errorText;
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool IsConnected => _isConnected;

    /// <summary>
    /// The pad has answered a valid Fan1 target read. This does not confirm rotor speed.
    /// </summary>
    public bool IsReady => _isReady;
    public int MinimumRpm => RazerCoolingPadProtocol.MinimumRpm;
    public int MaximumRpm => RazerCoolingPadProtocol.MaximumRpm;
    public int RpmStep => RazerCoolingPadProtocol.RpmStep;
    public string DeviceTargetRpmText => _deviceTargetRpmText;
    public string OperationStatusText => _operationStatusText;
    public string FanStatusText => FanLocked || SelectedFanControlIndex == 1
        ? CurveStatusText : FixedModeStatusText.Length > 0 ? FixedModeStatusText : OperationStatusText;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value))
            {
                return;
            }

            if (!value)
            {
                _whenIdle?.TrySetResult();
                _whenIdle = null;
            }

            OnPropertyChanged(nameof(CanApply));
            OnPropertyChanged(nameof(CanRefresh));
            OnPropertyChanged(nameof(CanSelectLighting));
            OnPropertyChanged(nameof(CanApplyLighting));
            OnPropertyChanged(nameof(CanApplyFixedMode));
            OnPropertyChanged(nameof(CanApplyCurve));
        }
    }

    private bool FanLocked => _hyperBoostActive || _service?.HyperBoostActive == true ||
        _getBladePerformanceMode?.Invoke() == BladePerformanceMode.Hyperboost;
    public bool CanApply => IsConnected && _isPadPoweredOn && !IsBusy && !_disposed && !FanLocked;
    public bool CanRefresh => !IsBusy && !_disposed;

    public Task RefreshAsync(CancellationToken cancellationToken = default) =>
        RefreshCoreAsync(false, cancellationToken);

    internal Task RefreshWithFanDiagnosticsAsync(CancellationToken cancellationToken) =>
        RefreshCoreAsync(true, cancellationToken);

    private async Task RefreshCoreAsync(bool readFanSample, CancellationToken cancellationToken)
    {
        if (!CanRefresh)
        {
            return;
        }

        if (!HasPendingCustomCurve) CancelFanAutoApply();
        IsBusy = true;
        try
        {
            await _curveTask;
            if (_disposed) return;
            SyncFanOwnership();
            if (_service is null || !_isPadPoweredOn)
            {
                await ConnectAndReadAsync(cancellationToken);
            }
            else
            {
                try
                {
                    await ReadCurrentAsync(cancellationToken);
                    SetReady(true);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    SetReady(false);
                    // A cached path can be stale after a replug. Rediscover once.
                    await ConnectAndReadAsync(cancellationToken, exception.Message);
                }
            }
            await SyncButtonsAsync(refresh: true, cancellationToken);
            if (readFanSample && !_disposed && _isPadPoweredOn && IsConnected && _service is { } service)
            {
                await service.LogFanSampleAsync(cancellationToken);
            }
        }
        catch (OperationCanceledException) when (_service != _buttonService || !IsReady)
        {
            // Cancellation can arrive between rediscovery and the first read.
            // Don't leave an old path armed without a usable input handler.
            SetReady(false);
            await SyncButtonsAsync(refresh: true, CancellationToken.None);
            throw;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ConnectAndReadAsync(
        CancellationToken cancellationToken,
        string? previousError = null)
    {
        RazerCoolingPadService? service;
        string? connectionError = previousError;
        try
        {
            service = await _connect(cancellationToken);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            service = null;
            connectionError = exception.Message;
        }

        if (_disposed) return;
        var sameEndpoint = service is not null && _service is { } previous &&
            StringComparer.OrdinalIgnoreCase.Equals(previous.DevicePath, service.DevicePath) &&
            StringComparer.OrdinalIgnoreCase.Equals(previous.PhysicalDeviceKey, service.PhysicalDeviceKey);
        // A powered-off controller can still answer reads; only re-enumerate until it powers on.
        if (!_isPadPoweredOn && sameEndpoint) return;
        if (_service != service) _service?.RetireLighting();
        if (service is null)
        {
            Volatile.Write(ref _service, null);
            SetConnected(false);
            SetError(connectionError is null
                ? string.Empty
                : AppStrings.FormatText("CoolingPadErrorRead", connectionError));
            return;
        }

        if (_service != service)
        {
            StopHostCurve();
            _hasFixedMode = _hasFirmwareMode = _hasLighting = false;
            _fanProfileName = null;
            _physicalGearSelected = false;
            _hyperBoostPreviousMode = null;
            _hyperBoostPreviousTarget = _hyperBoostLastRpm = null;
            SelectedFanControlIndex = SelectedCurveModeIndex = SelectedCurveSourceIndex = 0;
            ResetCurveDraft();
            OnPropertyChanged(nameof(LightingVisibility));
        }
        Volatile.Write(ref _service, service);
        if (!sameEndpoint)
        {
            _isPadPoweredOn = true;
            NotifyPowerStateChanged();
        }
        SetConnected(true);
        SyncFanOwnership();
        try
        {
            var studioWasOwner = IsStudioOwned;
            await ReadCurrentAsync(cancellationToken);
            await ApplyPersistedProfileCoreAsync(_lastPowerSource, cancellationToken, preserveLighting: studioWasOwner);
            if (_disposed || _service != service) return;
            SetReady(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            SetReady(false);
            // The preset endpoint can still recover a pad whose Fan1 target is invalid.
            if (!_hasFixedMode) await LoadFixedModeCoreAsync(null, cancellationToken);
            SetError(AppStrings.FormatText("CoolingPadErrorRead", exception.Message));
        }
    }

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (powerSource != _lastPowerSource || !HasPendingCustomCurve) CancelFanAutoApply();
        // Power/profile notifications may arrive while a page operation is awaiting
        // the device. Let it finish before resolving and replaying the profile.
        while (IsBusy)
        {
            _whenIdle ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            await _whenIdle.Task.WaitAsync(cancellationToken);
        }
        if (_disposed || _service is null)
        {
            _lastPowerSource = powerSource;
            return;
        }
        IsBusy = true;
        try
        {
            await _curveTask;
            await ApplyPersistedProfileCoreAsync(powerSource, cancellationToken);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> ApplyPersistedProfileCoreAsync(PowerSourceKind powerSource, CancellationToken cancellationToken,
        bool restoreFan = false, bool preserveLighting = false)
    {
        if (_disposed || _service is null || _getProfile?.Invoke() is not { } document) return false;

        SyncFanOwnership();
        var service = _service;
        var name = document.ActiveProfileName;
        var changed = _fanProfileName is not null &&
            (!StringComparer.OrdinalIgnoreCase.Equals(name, _fanProfileName) ||
             _lastPowerSource != PowerSourceKind.Unknown && powerSource != _lastPowerSource);
        _lastPowerSource = powerSource;
        var profile = ProfileResolver.Resolve(document, PadDescriptor, powerSource);
        if (changed || restoreFan)
        {
            _physicalGearSelected = false;
            ResetButtonCycle();
            ResetCurveDraft();
            SelectedFanControlIndex = SelectedCurveModeIndex = 0;
            SelectedCurveSourceIndex = (int)CurveSource(profile.CoolingPad);
        }
        var custom = string.Equals(
            profile.CoolingPad.FanMode, "Custom", StringComparison.OrdinalIgnoreCase);
        var smart = Enum.TryParse<RazerCoolingPadSmartMode>(profile.CoolingPad.FanMode, true, out var smartMode) &&
            Enum.IsDefined(smartMode);
        var leavingCurve = _curveActive && !custom && !smart;
        // A same-profile replay can still restore lighting, but the newer draft owns the fan.
        var replay = _physicalGearSelected || HasPendingCustomCurve ? CoolingPadProfileApplier.Replay.PreserveFan :
            restoreFan ? CoolingPadProfileApplier.Replay.HyperBoostExit :
            leavingCurve ? CoolingPadProfileApplier.Replay.CurveExit :
            changed ? CoolingPadProfileApplier.Replay.ProfileChange : CoolingPadProfileApplier.Replay.Refresh;
        var applier = new CoolingPadProfileApplier(
            (_, _) => Task.FromResult<RazerCoolingPadService?>(service));
        var (result, confirmed) = await applier.ApplyWithFanTargetAsync(
            new DeviceProfileApplyContext(document, PadDescriptor, powerSource, profile),
            cancellationToken, replay, suppressLighting: () => preserveLighting || IsStudioOwned);
        if (_disposed || service != _service) return false;
        LoadFixedPresetRpms(service, profile.CoolingPad);
        if (result.Items.FirstOrDefault(item => item.Key == "coolingpad.lighting") is { } lighting)
        {
            if (service.LightingState is { } state) ApplyLightingState(state);
            LightingStatusText = lighting.Error ?? string.Empty;
        }
        if (FanLocked) return false;
        var fan = result.Items.FirstOrDefault(item => item.Key == "coolingpad.fan");
        if (fan?.Status == ProfileSettingApplyStatus.Failed)
        {
            if (changed) StopHostCurve();
            ClearDeviceTarget();
            SetError(AppStrings.FormatText("CoolingPadErrorApply", fan.Error));
            return false;
        }
        _fanProfileName = name;
        if (replay == CoolingPadProfileApplier.Replay.PreserveFan || HasPendingCustomCurve) return true;
        if (leavingCurve) StopCurveAndSelectManual();
        if (confirmed is { } manualRpm)
        {
            ResetButtonCycle();
            UpdateDeviceTarget(manualRpm);
        }
        else if (fan is not null && Enum.TryParse<RazerCoolingPadFixedMode>(profile.CoolingPad.FanMode, true, out var mode)
            && Enum.IsDefined(mode))
        {
            if (fan.Status == ProfileSettingApplyStatus.Applied || replay != CoolingPadProfileApplier.Replay.Refresh)
                await RefreshTargetAfterModeChangeAsync(service, cancellationToken, mode);
            else if (_awaitingFixedTargetRpm is not null)
                await RefreshTargetAfterModeChangeAsync(service, cancellationToken);
            return fan.Status == ProfileSettingApplyStatus.Applied ||
                _confirmedRpm == CoolingPadProfileApplier.FixedPresetTargetRpm(profile.CoolingPad, mode, service);
        }
        else if (fan is not null && smart)
        {
            var source = CurveSource(profile.CoolingPad);
            var index = (int)smartMode - 2;
            if (replay == CoolingPadProfileApplier.Replay.Refresh && fan.Status == ProfileSettingApplyStatus.Skipped &&
                _curveActive && _activeCustomCurve.Count == 0 && (int)_activeCurveMode + 1 == index &&
                _activeCurveSource == source) return true;
            await RefreshTargetAfterModeChangeAsync(service, cancellationToken);
            if (!FanLocked && _performanceMonitor is not null)
            {
                SelectedCurveModeIndex = index;
                SelectedCurveSourceIndex = (int)source;
                ActivateSmartCurve(index, source);
            }
        }
        if (custom)
        {
            ReplayCustomCurveFromProfile(profile.CoolingPad, changed || restoreFan);
        }
        return _curveActive || fan?.Status == ProfileSettingApplyStatus.Applied || confirmed is not null;
    }

    public void RefreshLocalization() => OnPropertyChanged(string.Empty);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _buttonShutdown = SyncButtonsAsync(refresh: true, CancellationToken.None);
        RazerPrivateKeyInput.CoolingPadCycleHint -= OnCoolingPadCycleHint;
        RazerPrivateKeyInput.CoolingPadLightingCycleHint -= OnCoolingPadLightingCycleHint;
        RazerPrivateKeyInput.CoolingPadPowerStateChanged -= OnCoolingPadPowerStateHint;
        CancelFanAutoApply();
        try { StopCurveTimer(); }
        catch (System.Runtime.InteropServices.COMException) { /* Dispatcher already closing. */ }
    }

    public async ValueTask DisposeAsync()
    {
        // Unsubscribe and stop UI timers on the caller's dispatcher. The HID
        // cleanup runs independently, even if shutdown was already requested.
        Dispose();
        await _buttonShutdown.ConfigureAwait(false);
    }

    private async Task ReadCurrentAsync(CancellationToken cancellationToken)
    {
        var service = _service ?? throw new InvalidOperationException("The cooling pad is not connected.");
        var rpm = await service.ReadTargetRpmAsync(cancellationToken);
        SetError(string.Empty);
        // A refresh during the ramp must not invalidate an accepted smart-curve command.
        var accepted = _curveActive && _activeCustomCurve.Count == 0 && !FanLocked &&
            Environment.TickCount64 - _lastCurveConfirmedAt < CurveRecheckIntervalMs ? _lastCurveRpm : null;
        UpdateDeviceTarget(accepted ?? rpm);
        await LoadLightingCoreAsync(cancellationToken);
        // Stop can happen offline with the editor hidden and no output pump left to retry.
        if (_hasLighting && _studioRouter is { IsDisposed: false } router && router.NeedsRestore(StudioInstanceId) && router.Owns(service))
            await router.RefreshAsync(cancellationToken);
        await LoadFixedModeCoreAsync(rpm, cancellationToken);
    }

    private async Task RefreshTargetAfterModeChangeAsync(
        RazerCoolingPadService service, CancellationToken cancellationToken,
        RazerCoolingPadFixedMode? preset = null, bool justApplied = false)
    {
        ResetButtonCycle();
        if (preset is { } gear && gear != RazerCoolingPadFixedMode.Off)
        {
            SelectedFixedModeIndex = (int)gear;
            _awaitingFixedTargetRpm = _savedGearRpms[(int)gear];
            _awaitingFixedTargetAt = Environment.TickCount64;
        }
        try
        {
            var rpm = await service.ReadTargetRpmAsync(cancellationToken);
            if (_disposed || service != _service) return;
            UpdateDeviceTarget(rpm);
            SetReady(true);
            if (preset is { } mode && _awaitingFixedTargetRpm == rpm)
            {
                _awaitingFixedTargetRpm = null;
                ShowFixedMode((byte)mode, rpm, justApplied);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (_disposed || service != _service) return;
            ClearDeviceTarget();
            SetError(AppStrings.FormatText("CoolingPadErrorRead", exception.Message));
        }
    }

    private void UpdateDeviceTarget(int rpm, string? status = null, bool clearFixedModeStatus = true)
    {
        _confirmedRpm = rpm;
        if (clearFixedModeStatus)
            SetField(ref _fixedModeStatusText, string.Empty, nameof(FixedModeStatusText));
        if (_lastCurveRpm is { } curve && curve != rpm)
        {
            _lastCurveRpm = null;
            SetCurveStatus(string.Empty);
        }
        SetField(ref _deviceTargetRpmText, $"{rpm} RPM", nameof(DeviceTargetRpmText));
        SetField(ref _operationStatusText, status ?? AppStrings.FormatText("CoolingPadStatusRead", rpm),
            nameof(OperationStatusText));
    }

    private void SetConnected(bool connected)
    {
        if (!SetField(ref _isConnected, connected, nameof(IsConnected)))
        {
            return;
        }

        if (!connected)
        {
            RazerPrivateKeyInput.CoolingPadCycleHint -= OnCoolingPadCycleHint;
            RazerPrivateKeyInput.CoolingPadLightingCycleHint -= OnCoolingPadLightingCycleHint;
            RazerPrivateKeyInput.CoolingPadPowerStateChanged -= OnCoolingPadPowerStateHint;
            CancelFanAutoApply();
            _hasFixedMode = false;
            OnPropertyChanged(nameof(FixedModeVisibility));
            OnPropertyChanged(nameof(FixedPresetVisibility));
            _hyperBoostActive = false;
            _hyperBoostPreviousMode = null;
            _hyperBoostPreviousTarget = _hyperBoostLastRpm = null;
            StopCurveTimer();
            SetReady(false);
        }
        else
        {
            RazerPrivateKeyInput.CoolingPadCycleHint += OnCoolingPadCycleHint;
            RazerPrivateKeyInput.CoolingPadLightingCycleHint += OnCoolingPadLightingCycleHint;
            RazerPrivateKeyInput.CoolingPadPowerStateChanged += OnCoolingPadPowerStateHint;
            // The ticker stays on while the pad answers: it detects the EC entering
            // HyperBoost, not just a user-started curve.
            EnsureCurveTimer();
            _curveCancellation ??= new CancellationTokenSource();
            _curveTimer!.Start();
        }

        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Identity));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanSelectLighting));
        OnPropertyChanged(nameof(CanApplyLighting));
        OnPropertyChanged(nameof(CanApplyFixedMode));
        OnPropertyChanged(nameof(CanApplyCurve));
        OnPropertyChanged(nameof(CanEditCurvePoints));
        OnPropertyChanged(nameof(FixedPresetVisibility));
        OnPropertyChanged(nameof(CurveVisibility));
    }

    private void SetError(string error)
    {
        if (StringComparer.Ordinal.Equals(_errorText, error))
        {
            return;
        }

        _errorText = error;
        OnPropertyChanged(nameof(ErrorText));
        OnPropertyChanged(nameof(HasError));
    }

    private void SetReady(bool ready)
    {
        if (!_isPadPoweredOn) ready = false;
        if (!ready) ClearDeviceTarget();
        if (!SetField(ref _isReady, ready, nameof(IsReady))) return;
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanApplyFixedMode));
        OnPropertyChanged(nameof(CanApplyCurve));
        OnPropertyChanged(nameof(CanEditCurvePoints));
    }

    // Losing a confirmed setpoint during a write does not signal pad removal to HyperBoost.
    private void ClearDeviceTarget()
    {
        _confirmedRpm = null;
        SetField(ref _deviceTargetRpmText, "--", nameof(DeviceTargetRpmText));
        SetField(ref _operationStatusText, string.Empty, nameof(OperationStatusText));
        SetField(ref _fixedModeStatusText, string.Empty, nameof(FixedModeStatusText));
        SetField(ref _curveStatusText, string.Empty, nameof(CurveStatusText));
        _lastCurveRpm = null;
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException or ArgumentException or TimeoutException;

    private bool SetField<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new(propertyName));
        if (propertyName is nameof(OperationStatusText) or nameof(FixedModeStatusText) or nameof(CurveStatusText) or nameof(SelectedFanControlIndex))
            PropertyChanged?.Invoke(this, new(nameof(FanStatusText)));
    }
}
