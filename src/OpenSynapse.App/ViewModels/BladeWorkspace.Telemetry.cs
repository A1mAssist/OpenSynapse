using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BladeWorkspace
{
    private bool _startupStateSyncStarted;
    private bool _gameModeReadFromDevice;
    private bool _touchpadIndicatorReasserted;
    private bool _touchpadIndicatorConfirmed;
    private bool _touchpadStateRead;
    // A failed write is retried for a minute after the first read or a state
    // change; a cold boot can reject it or reset the lamp after it.
    // shortcut: the window is 60 s; extend it if a slower EC appears.
    private long _touchpadIndicatorRetryUntil;
    private long _touchpadIndicatorSyncedAt;
    private long _gameModeUserWriteAt;

    internal async Task InitializeAsync(CancellationToken cancellationToken)
    {
        // Recorded for diagnosis only: this build does not gate any mode on the SKU.
        _diagnosticLog.TryWrite(
            "blade",
            $"SystemSKU={SystemSkuReader.TryRead() ?? "<unreadable>"}");

        if (_gameModeReadFromDevice && _blade._bladeGameModeState is byte gameMode)
        {
            try
            {
                SetGameMode(await _deviceTelemetryReader.SetBladeGameModeAsync(
                    ActiveDescriptors,
                    gameMode != 0,
                    cancellationToken));
            }
            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
            {
                _diagnosticLog.TryWrite(
                    "device-operation",
                    $"game mode indicator startup sync failed: {exception}");
                SetDeviceOperationError(AppStrings.FormatText("LabeledError",
                    AppStrings.Text("Text_BF98AC8A"),
                    DeviceErrorPresenter.Format(exception.Message)));
            }
        }

        if (_touchpadController?.GetEnabled() is bool touchpadEnabled)
        {
            try
            {
                // Synapse mirrors the Windows touchpad state onto the EC on
                // startup so the indicator does not stay stale across restarts.
                await SyncObservedTouchpadIndicatorAsync(ActiveDescriptors, touchpadEnabled).WaitAsync(cancellationToken);
                if (!_touchpadIndicatorConfirmed)
                {
                    _diagnosticLog.TryWrite(
                        "device-operation",
                        $"touchpad indicator startup sync did not acknowledge enabled={touchpadEnabled}");
                }
            }
            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
            {
                _diagnosticLog.TryWrite(
                    "device-operation",
                    $"touchpad indicator startup sync failed: {exception}");
            }
        }
    }

    // Localization must not replay an old full snapshot over live observations or uncommitted editors.
    internal void RefreshLocalization()
    {
        IsApplyingTelemetry = true;
        try
        {
            _performanceModeCards = null;
            if (BladeDescriptor is { Access: DeviceAccessState.Available } && LastTelemetry is not null)
            {
                _blade.RefreshLabels();
                ApplyFanTelemetry(_blade._bladeTelemetryFanMode, _blade._bladeTelemetryFanModeRaw,
                    _blade._bladeTelemetryFanTargetRpm, CurrentFanCpuRpm, CurrentFanGpuRpm, _hasThermalPerformanceReading);
                OneTimeFullChargeText = FormatOptionalState(ConfirmedOneTimeFullCharge);
                StartupAnimationText = FormatOptionalState(_blade._bladeStartupAnimationEnabled);
                TouchpadText = CanSetTouchpad ? FormatOptionalState(_blade._confirmedBladeTouchpadEnabled) : AppStrings.Text("Text_72C29287");
                StatusText = AppStrings.Text(CanSetBrightness || CanSetPerformanceMode || CanSetChargeLimit ? "Text_A98448E8" : "Text_874ADE24");
            }
            NotifyStateChanged();
        }
        finally { IsApplyingTelemetry = false; }
    }

    internal void ApplyTelemetry(RazerDeviceTelemetry telemetry)
    {
        ApplyControls(telemetry.BladeSupport, telemetry.BladeKeyboardBrightness, telemetry.BladePerformanceMode, new(
            telemetry.BladeChargeLimitPercent, telemetry.BladeOneTimeFullChargeEnabled,
            telemetry.BladeCpuBoostMode, telemetry.BladeGpuBoostMode, telemetry.BladeMaxFanMode,
            telemetry.BladeCpuPowerBoostEnabled, telemetry.BladeLocalDimmingEnabled,
            telemetry.BladeKeyboardEffect, telemetry.BladeAdapterPower), full: true);
        if (_blade._bladeFanRange != telemetry.BladeFanRange)
        {
            _blade._bladeFanRange = telemetry.BladeFanRange;
            _fan().RefreshBladeFanCurveEditor();
        }
        if (telemetry.BladeLogoMode is BladeLogoMode logo)
        {
            SetLogo(logo);
            CanSetLogo = true;
        }
        else if (telemetry.BladeLogoEffectRaw is not null)
        {
            _blade.SetLogoUnavailable();
            OnPropertyChanged(nameof(LogoText));
            OnPropertyChanged(nameof(LogoIndex));
            CanSetLogo = true;
        }
        if (telemetry.BladeVcLed is bool vcLed)
        {
            _bladeVcLedConfirmed = vcLed;
            VcLedEnabled = vcLed;
            CanSetVcLed = true;
        }
        ApplyFanTelemetry(telemetry.BladeFanMode, telemetry.BladeFanModeRaw, telemetry.BladeFanTargetRpm,
            telemetry.BladeCurrentFanCpuRpm, telemetry.BladeCurrentFanGpuRpm, telemetry.BladePerformanceMode.HasValue,
            telemetry.BladeCpuTachometerUnsupported, telemetry.BladeGpuTachometerUnsupported);
        if (telemetry.BladeAdvancedFanCpuModeRaw is byte cpuFanMode)
        {
            AdvancedFanCpuModeRawText = FormatRawByte(cpuFanMode);
        }
        if (telemetry.BladeAdvancedFanGpuModeRaw is byte gpuFanMode)
        {
            AdvancedFanGpuModeRawText = FormatRawByte(gpuFanMode);
        }
        _blade._bladeGameModeWriteSupported = telemetry.BladeGamingModeWritable;
        OnPropertyChanged(nameof(CanSetGamingMode));
        OnPropertyChanged(nameof(CanApplyGamingMode));
        OnPropertyChanged(nameof(GamingModeVisibility));
        if (telemetry.BladeGameMode is { } gameMode) ApplyObservedGameMode(gameMode);
        else if (ActiveDescriptors.FirstOrDefault(device =>
                     DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
                     device.Access == DeviceAccessState.Available) is { } blade)
        {
            var enabled = ProfileResolver
                .Resolve(Profile, blade, CurrentPowerSource)
                .Blade.GamingModeEnabled == true;
            SetGameMode(new(enabled ? (byte)1 : (byte)0, 0, 0));
        }
        if (telemetry.BladeStartupAnimationEnabled is bool startupAnimationEnabled)
        {
            _blade._bladeStartupAnimationEnabled = startupAnimationEnabled;
            StartupAnimationEnabled = startupAnimationEnabled;
            StartupAnimationText = FormatOptionalState(startupAnimationEnabled);
            OnPropertyChanged(nameof(CanSetStartupAnimation));
            OnPropertyChanged(nameof(CanApplyStartupAnimation));
        }
        if (telemetry.BladeFnKeyMultimediaPrimary is bool fnKeyMultimediaPrimary)
        {
            SetFnKey(fnKeyMultimediaPrimary);
        }
        else if (_blade._bladeFnKeyMultimediaPrimary is not null)
        {
            SetFnKey(null);
        }
        SetAutoSleep(
            telemetry.BladeAutoSleepEnabled ?? _blade._bladeAutoSleepEnabled,
            telemetry.BladeAutoSleepWritable);
        SetTimeToDim(
            telemetry.BladeTimeToDim ?? _blade._bladeTimeToDim,
            telemetry.BladeTimeToDimWritable);
        SetIndicatorLed(
            telemetry.BladeIndicatorLedEnabled ?? _blade._bladeIndicatorLedEnabled,
            telemetry.BladeIndicatorLedWritable);
        SetGpuCardDetection(
            telemetry.BladeGpuCardDetection ?? _blade._bladeGpuCardDetection,
            telemetry.BladeGpuCardDetectionWritable);
        _applyFirmwareMcuVersion(telemetry.BladeMcuVersion);
        _blade._bladeSkuHardwareConfiguration = telemetry.BladeSkuHardwareConfiguration;
        if (telemetry.BladeNativeDisplayMode is BladeNativeDisplayMode nativeDisplayMode &&
            BladeModelCapabilities.SupportsNativeDisplayMode(
                _blade._bladeProductId, _blade._bladeSkuHardwareConfiguration))
        {
            _blade._bladeNativeDisplayMode = nativeDisplayMode;
            NativeDisplayModeIndex = (int)nativeDisplayMode;
            OnPropertyChanged(nameof(CanShowNativeDisplayMode));
            OnPropertyChanged(nameof(CanSetNativeDisplayMode));
            OnPropertyChanged(nameof(CanApplyNativeDisplayMode));
            OnPropertyChanged(nameof(NativeDisplayModeVisibility));
        }
        else
        {
            _blade._bladeNativeDisplayMode = null;
            NativeDisplayModeIndex = -1;
            OnPropertyChanged(nameof(CanShowNativeDisplayMode));
            OnPropertyChanged(nameof(CanSetNativeDisplayMode));
            OnPropertyChanged(nameof(CanApplyNativeDisplayMode));
            OnPropertyChanged(nameof(NativeDisplayModeVisibility));
        }
        if (ActiveDescriptors.Any(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) && device.Access == DeviceAccessState.Available))
        {
            ApplyTouchpadState();

            StatusText = telemetry.BladeKeyboardBrightness is not null ||
                         telemetry.BladePerformanceMode is not null ||
                         telemetry.BladeChargeLimitPercent is not null
                ? AppStrings.Text("Text_A98448E8")
                : AppStrings.Text("Text_874ADE24");
            QueueStartupStateSync();
        }
        // No blanket refresh on this path: it runs on every readout tick and would
        // rebuild every bound option list, closing an open combo box each time.
    }

    private void ApplyObservedGameMode(BladeGameModeTelemetry gameMode)
    {
        var hadState = _blade._bladeGameModeState is not null;
        var wasRead = _gameModeReadFromDevice;
        _gameModeReadFromDevice = true;
        if (_blade._bladeGameModeState == gameMode.GameMode)
        {
            return;
        }

        SetGameMode(gameMode);
        if (wasRead && hadState &&
            Environment.TickCount64 - _gameModeUserWriteAt > 3000)
        {
            // The Fn key changes the EC state directly; report it like a user
            // toggle so the toast still appears when the key path itself fails.
            GamingModeChangedByUser?.Invoke(gameMode.GameMode != 0);
        }
    }

    private void QueueStartupStateSync()
    {
        if (_startupStateSyncStarted || IsDisposed)
        {
            return;
        }

        _startupStateSyncStarted = true;
        _ = ObserveStartupStateSyncAsync();
    }

    private async Task ObserveStartupStateSyncAsync()
    {
        try
        {
            await InitializeAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("blade", $"startup state sync failed: {exception}");
        }
    }

    internal bool IsApplyingTelemetry { get; private set; }
    private BladeReadSupport? _readSupport;
    private bool Rejected(string capability) => _readSupport?.Rejected.Contains(capability) == true;
    private bool BoostRejected => Rejected(CapabilityIds.BoostGet);
    private bool PowerModeRejected => Rejected(CapabilityIds.PowerModeGet);

    private void ApplyReadSupport(BladeReadSupport? support)
    {
        if (_readSupport == support) return;
        var (effect, boost, power) = (Rejected(CapabilityIds.KeyboardEffectGet), BoostRejected, PowerModeRejected);
        _readSupport = support;
        if (Rejected(CapabilityIds.KeyboardBrightnessGet))
        {
            CanSetBrightness = false;
            BrightnessText = BrightnessSelectionText = "--";
        }
        if (Rejected(CapabilityIds.ThermalStateGet)) CanSetPerformanceMode = false;
        if (Rejected(CapabilityIds.ChargeLimitGet)) ClearChargeLimit();
        if (!power && PowerModeRejected) ApplyPowerControls(null, full: true);
        if (effect != Rejected(CapabilityIds.KeyboardEffectGet) && UsesFirmwareKeyboardLighting)
        {
            OnPropertyChanged(nameof(CanSetLighting));
            OnPropertyChanged(nameof(CanSetLightingSettings));
        }
        if (boost != BoostRejected || power != PowerModeRejected)
        {
            OnPropertyChanged(nameof(CanSetCpuBoost));
            OnPropertyChanged(nameof(CanSetGpuBoost));
            OnPropertyChanged(nameof(CanSetMaxFan));
            OnPropertyChanged(nameof(CpuBoostVisibility));
            OnPropertyChanged(nameof(GpuBoostVisibility));
            OnPropertyChanged(nameof(MaxFanVisibility));
            OnPropertyChanged(nameof(CustomPerformanceVisibility));
        }
    }

    private void ClearChargeLimit()
    {
        CanSetChargeLimit = false;
        ChargeLimitText = "--";
        ChargeLimitIndex = _blade._confirmedBladeChargeLimitIndex = -1;
        OnPropertyChanged(nameof(CanSetOneTimeFullCharge));
        OnPropertyChanged(nameof(CanApplyOneTimeFullCharge));
    }

    private void ApplyPowerControls(BladeLiveSettings? settings, bool full)
    {
        var dimming = settings?.LocalDimmingEnabled;
        if (full || dimming.HasValue && !CanApplyLocalDimming && dimming != _blade._bladeLocalDimmingEnabled)
        {
            _blade._bladeLocalDimmingEnabled = dimming;
            LocalDimmingEnabled = dimming == true;
            OnPropertyChanged(nameof(CanSetLocalDimming));
            OnPropertyChanged(nameof(CanApplyLocalDimming));
            OnPropertyChanged(nameof(LocalDimmingVisibility));
        }
        var boost = settings?.CpuPowerBoostEnabled;
        if (full || boost.HasValue && !CanApplyCpuPowerBoost && boost != _blade._bladeCpuPowerBoostEnabled)
        {
            _blade._bladeCpuPowerBoostEnabled = boost;
            CpuPowerBoostEnabled = boost == true;
            OnPropertyChanged(nameof(CanSetCpuPowerBoost));
            OnPropertyChanged(nameof(CanApplyCpuPowerBoost));
            OnPropertyChanged(nameof(CpuPowerBoostVisibility));
        }
        if (settings is null || settings.OneTimeFullChargeEnabled is bool once && (full || once != ConfirmedOneTimeFullCharge))
            SetOneTimeFullChargeState(settings?.OneTimeFullChargeEnabled);
    }

    private void ApplyControls(BladeReadSupport? support, byte? brightness, BladePerformanceMode? mode,
        BladeLiveSettings? settings, bool full)
    {
        // Do not turn a focused control's binding update into another hardware write.
        IsApplyingTelemetry = true;
        try
        {
            if (full || support is not null) ApplyReadSupport(support);
            if (brightness is byte level)
            {
                var percent = Math.Round(level * 100d / 255, MidpointRounding.AwayFromZero);
                if (!full && Math.Abs(_blade._confirmedBladeBrightnessPercent - percent) > 0.5)
                    _diagnosticLog.TryWrite("blade-live", $"brightness {_blade._confirmedBladeBrightnessPercent}% -> {percent:0}%");
                if (!_isBrightnessRestorePending()) SetBrightness(level);
                CanSetBrightness = true;
            }
            var active = IsSelectedPerformancePowerActive;
            if (mode is { } performance)
            {
                if (AcceptsPerformanceModeTelemetry(performance))
                    SetPerformanceMode(performance, updateEditor: active);
                CanSetPerformanceMode = true;
            }
            if (settings is null) return;
            if (settings.CpuBoost is { } cpu && AcceptsCpuBoostTelemetry(cpu))
            {
                if (active) SetCpuBoost(cpu);
                else _blade.ConfirmCpuBoost(cpu);
            }
            if (settings.GpuBoost is { } gpu && AcceptsGpuBoostTelemetry(gpu))
            {
                if (active) SetGpuBoost(gpu);
                else _blade.ConfirmGpuBoost(gpu);
            }
            if (settings.MaxFan is { } max && AcceptsMaxFanTelemetry(max))
            {
                if (active) SetMaxFan(max);
                else _blade._confirmedBladeMaxFanEnabled = max == BladeMaxFanMode.Enabled;
            }
            if (!PowerModeRejected) ApplyPowerControls(settings, full);
            if (settings.ChargeLimitPercent is int limit && (full || ChargeLimitIndex == _blade._confirmedBladeChargeLimitIndex))
            {
                if (full || (uint)ChargeLimitIndex >= BladeChargeLimits.Length || BladeChargeLimits[ChargeLimitIndex] != limit)
                    SetChargeLimit(limit);
                CanSetChargeLimit = true;
            }
        }
        finally { IsApplyingTelemetry = false; }
    }

    internal void ApplyLiveTelemetry(RazerDeviceLiveTelemetry telemetry)
    {
        if (telemetry.BladeSupport is { } support && _readSupport is not null && !support.Matches(_readSupport.Device)) return;
        ApplyControls(telemetry.BladeSupport, telemetry.BladeKeyboardBrightness,
            telemetry.BladePerformanceMode, telemetry.BladeSettings, full: false);
        // Game mode and the touchpad toggle only change through the Fn keys, so
        // they are not part of the fan/performance readout the device page polls.
        // Reading them here keeps a failed first read at boot from sticking.
        if (telemetry.BladeGameMode is { } gameMode)
        {
            if (_blade._bladeGameModeState != gameMode.GameMode)
            {
                _diagnosticLog.TryWrite(
                    "blade-live",
                    $"game mode {_blade._bladeGameModeState?.ToString() ?? "?"} -> {gameMode.GameMode}");
            }
            ApplyObservedGameMode(gameMode);
        }
        if (ActiveDescriptors.Any(device =>
                DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) &&
                device.Access == DeviceAccessState.Available))
        {
            ApplyTouchpadState();
            if (!_touchpadIndicatorReasserted && _touchpadStateRead)
            {
                // The Fn/lighting take-over runs after the first read; re-send once
                // it has settled so the EC cannot leave the indicator latched off.
                _touchpadIndicatorReasserted = true;
                _ = SyncObservedTouchpadIndicatorAsync(
                    ActiveDescriptors, _blade._confirmedBladeTouchpadEnabled);
            }
        }
        ApplyFanTelemetry(telemetry.BladeFanMode, telemetry.BladeFanModeRaw, telemetry.BladeFanTargetRpm,
            telemetry.BladeCurrentFanCpuRpm, telemetry.BladeCurrentFanGpuRpm, telemetry.BladePerformanceMode.HasValue,
            telemetry.BladeCpuTachometerUnsupported, telemetry.BladeGpuTachometerUnsupported);
    }

    private void SetFanReading(BladeFanMode? mode, byte? rawMode, int? targetRpm, bool performanceRead)
    {
        // A good fan byte alone is insufficient when the two performance bytes disagree.
        var couldControl = CanSetFan;
        var modeChanged = _blade._bladeTelemetryFanMode != mode || _blade._bladeTelemetryFanModeRaw != rawMode;
        _hasThermalPerformanceReading = performanceRead;
        _blade._bladeTelemetryFanTargetRpm = targetRpm;
        _blade._bladeTelemetryFanMode = mode;
        _blade._bladeTelemetryFanModeRaw = rawMode;
        if (modeChanged)
            _fan().ObserveFanTelemetry(mode, targetRpm);
        if (couldControl == CanSetFan) return;

        if (!modeChanged) _fan().RaiseCurveStateChanged();
        OnPropertyChanged(nameof(FanControlVisibility));
        OnPropertyChanged(nameof(CanSetFan));
        OnPropertyChanged(nameof(CanWritePerformanceMode));
        OnPropertyChanged(nameof(PerformanceCompatibilityVisibility));
        OnPropertyChanged(nameof(CanSetCpuBoost));
        OnPropertyChanged(nameof(CanSetGpuBoost));
        OnPropertyChanged(nameof(CanSetMaxFan));
    }

    private void ApplyFanTelemetry(BladeFanMode? mode, byte? rawMode, int? targetRpm, int? cpuRpm, int? gpuRpm,
        bool performanceRead, bool? cpuUnsupported = null, bool? gpuUnsupported = null)
    {
        var previousVisibility = FanCardVisibility;
        var previousUnavailableVisibility = FanSpeedUnavailableVisibility;
        var cpuRpmUnsupported = cpuUnsupported ?? _blade._bladeCurrentFanCpuRpmUnsupported;
        var gpuRpmUnsupported = gpuUnsupported ?? _blade._bladeCurrentFanGpuRpmUnsupported;
        _blade._bladeCurrentFanCpuRpmUnsupported = cpuRpmUnsupported;
        _blade._bladeCurrentFanGpuRpmUnsupported = gpuRpmUnsupported;
        SetFanReading(mode, rawMode, targetRpm, performanceRead);
        var status = rawMode is byte raw ? AppStrings.FormatText("BladeFanFirmwareStatus", raw) : "--";
        if (rawMode.HasValue && !CanSetFan)
            status += " · " + AppStrings.Text("Loc_AAABCC9222.Text");
        FanText = mode switch
        {
            BladeFanMode.Automatic when cpuRpm.HasValue && gpuRpm.HasValue =>
                AppStrings.FormatText("AutomaticFanSpeed", cpuRpm, gpuRpm),
            BladeFanMode.Automatic => AppStrings.Text("Text_E3D822CF"),
            BladeFanMode.Manual when targetRpm.HasValue && cpuRpm.HasValue && gpuRpm.HasValue =>
                AppStrings.FormatText("ManualFanCurrentSpeed", targetRpm, cpuRpm, gpuRpm),
            BladeFanMode.Manual when targetRpm.HasValue => AppStrings.FormatText("ManualFanSpeed", targetRpm),
            BladeFanMode.Manual => AppStrings.Text("Text_85CC42C6"),
            _ => status,
        };
        FanModeText = mode switch
        {
            BladeFanMode.Automatic => AppStrings.Text("Text_E3D822CF"),
            BladeFanMode.Manual => AppStrings.Text("Text_71816F86"),
            _ => status,
        };
        FanTargetRpmText = mode == BladeFanMode.Manual && targetRpm.HasValue ? $"{targetRpm:N0} RPM" : "--";
        CurrentFanCpuRpm = cpuRpm;
        CurrentFanGpuRpm = gpuRpm;
        if (previousVisibility != FanCardVisibility) OnPropertyChanged(nameof(FanCardVisibility));
        CurrentFanCpuRpmText = BladeViewModel.FormatCurrentFanRpm(cpuRpm, cpuRpmUnsupported);
        CurrentFanGpuRpmText = BladeViewModel.FormatCurrentFanRpm(gpuRpm, gpuRpmUnsupported);
        if (previousUnavailableVisibility != FanSpeedUnavailableVisibility)
            OnPropertyChanged(nameof(FanSpeedUnavailableVisibility));
    }

    internal void ResetTelemetry()
    {
        _readSupport = null;
        StatusText = AppStrings.Text("Text_4626A505");
        BrightnessText = "--";
        BrightnessPercent = 0;
        _blade._confirmedBladeBrightnessPercent = 0;
        BrightnessSelectionText = "--";
        CanSetBrightness = false;
        PerformanceModeText = "--";
        PerformanceModeIndex = -1;
        _blade._confirmedBladePerformanceModeIndex = -1;
        OnPropertyChanged(nameof(CustomPerformanceVisibility));
        CanSetPerformanceMode = false;
        ApplyFanTelemetry(null, null, null, null, null, performanceRead: false, cpuUnsupported: false, gpuUnsupported: false);
        AdvancedFanCpuModeRawText = "--";
        AdvancedFanGpuModeRawText = "--";
        _gameModeReadFromDevice = false;
        _gameModeUserWriteAt = 0;
        _touchpadStateRead = false;
        SetGameMode(null);
        _blade._bladeGameModeWriteSupported = false;
        OnPropertyChanged(nameof(CanSetGamingMode));
        OnPropertyChanged(nameof(CanApplyGamingMode));
        OnPropertyChanged(nameof(GamingModeVisibility));
        StartupAnimationText = "--";
        _blade._bladeStartupAnimationEnabled = null;
        StartupAnimationEnabled = false;
        OnPropertyChanged(nameof(CanSetStartupAnimation));
        SetAutoSleep(null, false);
        SetTimeToDim(null, false);
        SetIndicatorLed(null, false);
        SetGpuCardDetection(null, false);
        _blade._bladeFnKeyMultimediaPrimary = null;
        _blade._bladeFnKeyText = "--";
        OnPropertyChanged(nameof(FnKeyText));
        OnPropertyChanged(nameof(FnKeyMultimediaPrimary));
        OnPropertyChanged(nameof(CanSetFnKey));
        OnPropertyChanged(nameof(CanApplyFnKey));
        OnPropertyChanged(nameof(FnKeyCardVisibility));
        OnPropertyChanged(nameof(FnKeyFunctionPrimarySelected));
        _blade._bladeNativeDisplayMode = null;
        _blade._bladeSkuHardwareConfiguration = null;
        NativeDisplayModeIndex = -1;
        OnPropertyChanged(nameof(CanSetNativeDisplayMode));
        OnPropertyChanged(nameof(CanApplyNativeDisplayMode));
        OnPropertyChanged(nameof(NativeDisplayModeVisibility));
        ApplyPowerControls(null, full: true);
        ClearChargeLimit();
        ClearCustomPerformance();
        LogoText = "--";
        LogoIndex = -1;
        _blade._confirmedBladeLogoIndex = -1;
        CanSetLogo = false;
        _bladeVcLedEnabled = false;
        _bladeVcLedConfirmed = false;
        CanSetVcLed = false;
        OnPropertyChanged(nameof(VcLedEnabled));
        TouchpadText = "--";
        TouchpadEnabled = false;
        _blade._confirmedBladeTouchpadEnabled = false;
        _blade._canSetBladeTouchpad = false;
        OnPropertyChanged(nameof(CanSetTouchpad));
        OnPropertyChanged(nameof(CanSetCpuBoost));
        OnPropertyChanged(nameof(CanSetGpuBoost));
        OnPropertyChanged(nameof(CanSetMaxFan));
        NotifyStateChanged();
    }
}
