using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// The cooling-pad card shows the device's confirmed target, separate from the
/// editable manual setpoint. Curves and profile replay also change that target.
/// </summary>
public sealed partial class RazerCoolingPadViewModel : INotifyPropertyChanged, IDisposable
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
    private bool _isConnected;
    private bool _isReady;
    private bool _isBusy;
    private TaskCompletionSource? _whenIdle;
    private bool _hasInitialTarget;
    private double _targetRpm = RazerCoolingPadProtocol.MinimumRpm;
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
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Name => RazerCoolingPadService.DeviceName;
    public string CategoryText => AppStrings.Text("CoolingPadCategory");
    public string Identity => _service is null ? string.Empty : $"VID_1532 / PID_{_service.ProductId:X4}";
    public string IconGlyph => "\uE7F8";
    public string StatusText => AppStrings.Text(IsConnected ? "CoolingPadStatusConnected" : "CoolingPadStatusNotConnected");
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

    public double TargetRpm
    {
        get => _targetRpm;
        set
        {
            if (SetField(ref _targetRpm, NormalizeTarget((int)Math.Round(value))))
            {
                OnPropertyChanged(nameof(CanApply));
            }
        }
    }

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
    public bool CanApply => IsConnected && !IsBusy && !_disposed && !FanLocked;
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

        IsBusy = true;
        try
        {
            await _curveTask;
            if (_disposed) return;
            SyncFanOwnership();
            if (_service is null)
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
            if (readFanSample && !_disposed && IsConnected && _service is { } service)
            {
                await service.LogFanSampleAsync(cancellationToken);
            }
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

        if (service is null)
        {
            _service = null;
            _hasInitialTarget = false;
            SetConnected(false);
            SetError(connectionError is null
                ? string.Empty
                : AppStrings.FormatText("CoolingPadErrorRead", connectionError));
            return;
        }

        if (_service != service) _hasFixedMode = _hasInitialTarget = false;
        _service = service;
        SetConnected(true);
        SyncFanOwnership();
        try
        {
            await ReadCurrentAsync(cancellationToken);
            await ApplyPersistedProfileCoreAsync(_lastPowerSource, cancellationToken);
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
        // Power/profile notifications may arrive while a page operation is awaiting
        // the device. Let it finish before resolving and replaying the profile.
        while (IsBusy)
        {
            _whenIdle ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
            await _whenIdle.Task.WaitAsync(cancellationToken);
        }
        _lastPowerSource = powerSource;
        if (_disposed || _service is null) return;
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
        bool restoreFan = false)
    {
        if (_disposed || _service is null || _getProfile?.Invoke() is not { } document) return false;

        SyncFanOwnership();
        var service = _service;
        var profile = ProfileResolver.Resolve(document, PadDescriptor, powerSource);
        var custom = string.Equals(
            profile.CoolingPad.FanMode, "Custom", StringComparison.OrdinalIgnoreCase);
        var applier = new CoolingPadProfileApplier(
            (_, _) => Task.FromResult<RazerCoolingPadService?>(service));
        var (result, confirmed) = await applier.ApplyWithFanTargetAsync(
            new DeviceProfileApplyContext(document, PadDescriptor, powerSource, profile),
            cancellationToken, restoreFan);
        if (_disposed || service != _service) return false;
        LoadFixedPresetRpms(service, profile.CoolingPad);
        if (result.Items.FirstOrDefault(item => item.Key == "coolingpad.lighting") is { } lighting)
        {
            if (service.LightingState is { } state) ApplyLightingState(state);
            LightingStatusText = lighting.Error ?? string.Empty;
        }
        if (FanLocked) return false;
        var fan = result.Items.FirstOrDefault(item => item.Key == "coolingpad.fan");
        if (!custom && _curveActive) StopCurveAndSelectManual();
        if (fan?.Status == ProfileSettingApplyStatus.Failed)
        {
            ClearDeviceTarget();
            SetError(AppStrings.FormatText("CoolingPadErrorApply", fan.Error));
        }
        else if (confirmed is { } rpm)
        {
            ShowManualTarget(rpm);
            UpdateDeviceTarget(rpm);
        }
        else if (fan is not null && Enum.TryParse<RazerCoolingPadFixedMode>(profile.CoolingPad.FanMode, true, out var mode)
            && Enum.IsDefined(mode))
        {
            await RefreshTargetAfterModeChangeAsync(service, cancellationToken, mode);
        }
        else if (fan is not null && Enum.TryParse<RazerCoolingPadSmartMode>(profile.CoolingPad.FanMode, true, out var smartMode)
            && Enum.IsDefined(smartMode))
        {
            await RefreshTargetAfterModeChangeAsync(service, cancellationToken);
            if (!FanLocked && _performanceMonitor is not null)
            {
                SelectedCurveModeIndex = (int)smartMode - 2;
                SelectedCurveSourceIndex = profile.CoolingPad.FanCurve?.TemperatureMode switch
                {
                    BladeFanCurveTemperatureMode.Gpu => 1,
                    BladeFanCurveTemperatureMode.Both => 2,
                    _ => 0,
                };
                ActivateSmartCurve(SelectedCurveModeIndex, (RazerCoolingPadTemperatureSource)SelectedCurveSourceIndex);
            }
        }
        if (custom)
        {
            ReplayCustomCurveFromProfile(profile.CoolingPad);
        }
        return fan is not null;
    }

    [ProfileSetting("coolingpad.fan-target", DeviceCategory.CoolingPad)]
    public async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApply || _service is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var target = (int)Math.Round(TargetRpm);
            await _curveTask;
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || !IsConnected || FanLocked) return;
            var previous = await ReadCoolingModeOrDefaultAsync(cancellationToken);
            if (FanLocked) return;
            var actual = await _service.SetSpeedRpmAsync(target, cancellationToken);
            if (FanLocked) return;
            if (!await SaveProfileAsync(profile =>
                {
                    profile.FanMode = "Manual";
                    profile.FanTargetRpm = target;
                }, cancellationToken))
            {
                await RestoreCoolingModeAsync(previous, CancellationToken.None);
                if (previous is { ModeId: <= 2 or 6 } state)
                {
                    TargetRpm = NormalizeTarget(state.Rpm);
                }

                SetError(AppStrings.FormatText("CoolingPadErrorApply", "profile save failed"));
                return;
            }

            StopCurveAndSelectManual();
            ShowManualTarget(actual);
            UpdateDeviceTarget(actual, AppStrings.FormatText("CoolingPadStatusApplied", target, actual));
            SetError(string.Empty);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (FanLocked) return;
            ClearDeviceTarget();
            SetError(AppStrings.FormatText("CoolingPadErrorApply", exception.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void RefreshLocalization() => OnPropertyChanged(string.Empty);

    public void Dispose() { _disposed = true; StopCurveTimer(); }

    private async Task ReadCurrentAsync(CancellationToken cancellationToken)
    {
        var service = _service ?? throw new InvalidOperationException("The cooling pad is not connected.");
        var rpm = await service.ReadTargetRpmAsync(cancellationToken);
        SetError(string.Empty);
        UpdateDeviceTarget(rpm);
        await LoadLightingCoreAsync(cancellationToken);
        await LoadFixedModeCoreAsync(rpm, cancellationToken);
        if (!_hasInitialTarget)
        {
            _targetRpm = NormalizeTarget(rpm);
            _hasInitialTarget = true;
            OnPropertyChanged(nameof(TargetRpm));
        }
    }

    private async Task RefreshTargetAfterModeChangeAsync(
        RazerCoolingPadService service, CancellationToken cancellationToken,
        RazerCoolingPadFixedMode? preset = null, bool justApplied = false)
    {
        try
        {
            var rpm = await service.ReadTargetRpmAsync(cancellationToken);
            if (_disposed || service != _service) return;
            UpdateDeviceTarget(rpm);
            SetReady(true);
            if (preset is { } mode)
            {
                // 0D:81 is the separate Fan1 target. Treat it as the active fixed
                // preset only when 0D:90 still reports the same mode and speed.
                var state = await service.ReadCoolingModeAsync(cancellationToken);
                if (_disposed || service != _service) return;
                if (state.ModeId == (byte)mode && state.Rpm == rpm)
                    ShowFixedMode((byte)mode, state.Rpm, justApplied);
                else
                    ShowManualTarget(rpm);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (_disposed || service != _service) return;
            ClearDeviceTarget();
            SetError(AppStrings.FormatText("CoolingPadErrorRead", exception.Message));
        }
    }

    private void UpdateDeviceTarget(int rpm, string? status = null)
    {
        _confirmedRpm = rpm;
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
        if (!ready) ClearDeviceTarget();
        if (!SetField(ref _isReady, ready, nameof(IsReady))) return;
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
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

    private static int NormalizeTarget(int rpm)
    {
        var clamped = Math.Clamp(
            rpm,
            RazerCoolingPadProtocol.MinimumRpm,
            RazerCoolingPadProtocol.MaximumRpm);
        return (int)Math.Round(
            clamped / (double)RazerCoolingPadProtocol.RpmStep,
            MidpointRounding.AwayFromZero) * RazerCoolingPadProtocol.RpmStep;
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
