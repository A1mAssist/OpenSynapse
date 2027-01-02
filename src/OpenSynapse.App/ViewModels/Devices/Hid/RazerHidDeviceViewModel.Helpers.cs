using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel : INotifyPropertyChanged
{
    public void RefreshLocalization()
    {
        _firmware?.RefreshLocalization();
        _dynamicSensitivityModeOptions = null;
        foreach (var row in DpiStages) row.RefreshLocalization();
        foreach (var cell in MatrixCells) cell.RefreshLocalization();
        foreach (var row in KnobStages) row.RefreshLocalization();
        RefreshCommandDialLocalization();
        foreach (var row in WirelessDevices) row.RefreshLocalization();
        Soundbar?.RefreshLocalization();
        Speaker?.RefreshLocalization();
        OnPropertyChanged(string.Empty);
    }

    private void ReplaceDpiStages(RazerHidDpiStages state, bool confirm = true)
    {
        if (confirm)
        {
            _confirmedMouseDpiStages = state;
            _rememberedMouseDpiStages = state.Stages.Count > 1 ? state : ReadRememberedDpiStages();
        }
        DpiStages.Clear();
        foreach (var stage in state.Stages)
        {
            var row = new RazerHidDpiStageRowViewModel(stage.Number, stage.X, stage.Y, stage.Z, CanWriteDpiStages,
                DpiStep, MaximumDpi, Connection.Definition.SupportsIndependentDpi);
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName is not (nameof(row.X) or nameof(row.Y))) return;
                OnPropertyChanged(nameof(CanEditDpiStages));
                NotifyDpiStageModeChanged();
            };
            DpiStages.Add(row);
        }
        ActiveDpiStage = state.ActiveStage;
        foreach (var row in DpiStages) row.SetActive(row.Number == ActiveDpiStage);
        OnPropertyChanged(nameof(CanEditDpiStages));
        NotifyDpiStageModeChanged();
    }

    private RazerHidLightingZoneCapabilities? SelectedZoneCapabilities =>
        Connection.LightingZones.GetValueOrDefault(SelectedLightingZone);

    private bool IsVisibleLightingZone(RazerHidLedZone zone)
    {
        if (RequiresRescan) return false;
        if (!Connection.LightingZones.TryGetValue(zone, out var capabilities)) return false;
        var hardwareBrightness = !UsesSoftwareBrightness;
        return Has(RazerHidBackendCapability.LightingEffectWrite) &&
                capabilities.LightingEffects.Any(effect => effect != RazerHidLightingEffect.Custom &&
                !_unsupportedLighting.Contains((zone, effect))) ||
            hardwareBrightness && capabilities.CanReadBrightness && !_unsupportedBrightnessReads.Contains(zone) ||
            hardwareBrightness && capabilities.CanWriteBrightness && !_unsupportedBrightnessWrites.Contains(zone) ||
            capabilities.CanReadState && !_unsupportedLedStateReads.Contains(zone) ||
            capabilities.CanWriteState && !_unsupportedLedStateWrites.Contains(zone);
    }

    private bool Has(RazerHidBackendCapability capability) =>
        !RequiresRescan && Connection.EffectiveCapabilities.Contains(capability) && !_unsupported.Contains(capability);

    public int ProtocolAvailableCount =>
        ProtocolTotalCount - Connection.UnavailableCapabilities(_unsupported, MappingProtocolErrors).Count();

    private bool HasAny(params RazerHidBackendCapability[] capabilities) => capabilities.Any(Has);

    private bool CanUse(RazerHidBackendCapability capability) => CanWrite && Has(capability);

    private static Visibility VisibleWhen(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private async Task RunWriteAsync(
        RazerHidBackendCapability capability,
        Func<bool> isBusy,
        Action<bool> setBusy,
        Func<Task> operation,
        CancellationToken cancellationToken)
    {
        if (!CanUse(capability) || isBusy())
        {
            return;
        }
        setBusy(true);
        _operationSucceeded = false;
        _operationStatusOverride = null;
        OnPropertyChanged(nameof(OperationStatusText));
        try
        {
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(
                Connection.Definition.ProductId, InstanceId);
            await operation();
            ErrorText = string.Empty;
            _operationSucceeded = true;
            OnPropertyChanged(nameof(OperationStatusText));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HandleFailure(exception, capability);
        }
        finally
        {
            setBusy(false);
        }
    }

    private async Task RunZoneWriteAsync(
        Func<bool> isSupported,
        Func<bool> isBusy,
        Action<bool> setBusy,
        Func<Task> operation,
        CancellationToken cancellationToken,
        Action? onNotSupported = null)
    {
        if (!CanWrite || !isSupported() || isBusy())
        {
            return;
        }
        setBusy(true);
        _operationSucceeded = false;
        _operationStatusOverride = null;
        OnPropertyChanged(nameof(OperationStatusText));
        try
        {
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(
                Connection.Definition.ProductId, InstanceId);
            await operation();
            ErrorText = string.Empty;
            _operationSucceeded = true;
            OnPropertyChanged(nameof(OperationStatusText));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (NotSupportedException exception) when (exception.InnerException is not RazerCommandRejectedException)
        {
            onNotSupported?.Invoke();
            ErrorText = LocalizeProtocolError(exception);
        }
        catch (Exception exception)
        {
            HandleFailure(exception);
        }
        finally
        {
            setBusy(false);
        }
    }

    private async Task ReadOptionalAsync(RazerHidBackendCapability capability, Func<Task> read)
    {
        if (!Has(capability) || RequiresRescan)
        {
            return;
        }
        try
        {
            await read();
        }
        catch (Exception exception)
        {
            HandleOptionalFailure(exception, capability);
        }
    }

    private async Task ReadZoneAsync(RazerHidLedZone zone, HashSet<RazerHidLedZone> unsupported, Func<Task> read)
    {
        try
        {
            await read();
        }
        catch (NotSupportedException exception) when (exception.InnerException is not RazerCommandRejectedException)
        {
            unsupported.Add(zone);
            OnLightingSelectionChanged();
        }
        catch (Exception exception) when (exception is InvalidOperationException or ArgumentException or InvalidDataException or IOException or NotSupportedException)
        {
            if (IsOptionalReadIdle(exception))
            {
                _log?.Invoke($"lighting {zone} read deferred while idle: {exception.GetType().Name}: {exception.Message}");
                return;
            }
            ErrorText = LocalizeProtocolError(exception);
            _log?.Invoke($"lighting {zone} read failed: {exception.GetType().Name}: {exception.Message}");
        }
    }

    private void HandleFailure(Exception exception, RazerHidBackendCapability? capability = null)
    {
        if (exception is RazerPeripheralFirmwareMaintenanceException) return;
        _log?.Invoke(
            $"device failure ({capability?.ToString() ?? "device"}): " +
            $"{exception.GetType().Name}: {exception.Message}");
        _operationSucceeded = false;
        _operationStatusOverride = null;
        OnPropertyChanged(nameof(OperationStatusText));
        if (exception is AggregateException dpiFailure &&
            capability is RazerHidBackendCapability.DpiWrite or RazerHidBackendCapability.DpiStagesWrite)
        {
            InvalidateDpiAfterRollback();
            if (IsTransportFailure(dpiFailure)) MarkRequiresRescan();
            else ErrorText = LocalizeProtocolError(dpiFailure.InnerExceptions[0], capability);
            return;
        }
        if (RazerHidDeviceService.IsWirelessLinkDownFailure(exception))
        {
            ErrorText = AppStrings.Text("RazerHidDeviceWirelessIdle");
            return;
        }
        if (exception is RazerEndpointContentionException or RazerDeviceTimeoutException or RazerReportMismatchException or RazerHidReadPendingException)
        {
            // A missing or overwritten reply doesn't revoke a supported capability.
            ErrorText = LocalizeProtocolError(exception, capability);
            return;
        }
        if (exception is NotSupportedException { InnerException: not RazerCommandRejectedException } &&
            capability is { } unsupported)
        {
            _unsupported.Add(unsupported);
            OnCapabilityChanged();
        }
        if (exception is RazerHidProfileSaveException)
        {
            ErrorText = AppStrings.Text("RazerHidLightingProfileSaveFailed");
            return;
        }
        if (exception is RazerHidSettingProfileSaveException settingSave)
        {
            if (settingSave.RollbackFailed && capability is RazerHidBackendCapability.DpiWrite or RazerHidBackendCapability.DpiStagesWrite)
                InvalidateDpiAfterRollback();
            ErrorText = AppStrings.Text(RequiresRescan ? "RazerHidProtocolRescanRequired" : settingSave.RollbackFailed
                ? "RazerHidSettingProfileSaveRollbackFailed"
                : "RazerHidSettingProfileSaveFailed");
            return;
        }
        if (IsTransportFailure(exception))
        {
            MarkRequiresRescan();
            return;
        }
        ErrorText = LocalizeProtocolError(exception, capability);
    }

    private static bool IsTransportFailure(Exception error) => error is AggregateException aggregate
        ? aggregate.InnerExceptions.Any(IsTransportFailure)
        : error.InnerException is AggregateException rollback ? IsTransportFailure(rollback)
        : error is (IOException and not RazerHidReadPendingException) or Win32Exception or UnauthorizedAccessException or COMException ||
            error.InnerException is { } inner && IsTransportFailure(inner);

    private void MarkRequiresRescan()
    {
        ErrorText = AppStrings.Text("RazerHidProtocolRescanRequired");
        RequiresRescan = true;
        OnCapabilityChanged();
    }

    /// <summary>
    /// Optional failures stay local; only an unsupported reply removes a capability.
    /// </summary>
    private void HandleOptionalFailure(Exception exception, RazerHidBackendCapability capability)
    {
        if (exception is RazerPeripheralFirmwareMaintenanceException or OperationCanceledException) return;
        _log?.Invoke(exception is COMException
            ? $"optional {capability} failed: COMException pid={Connection.Definition.ProductId:X4} " +
              $"HRESULT=0x{exception.HResult:X8}: {exception.Message} {exception.StackTrace}"
            : $"optional {capability} failed: {exception.GetType().Name}: {exception.Message}");
        if (IsOptionalReadIdle(exception)) return;
        if (exception is RazerCommandUnsupportedException && capability != RazerHidBackendCapability.DynamicSensitivityRead)
        {
            Connection.ExcludeUnsupportedRead(capability);
            OnCapabilityChanged();
            return;
        }
        var modTap = capability == RazerHidBackendCapability.ModTapRead;
        if (exception is NotSupportedException && !(modTap && exception.InnerException is RazerCommandRejectedException))
        {
            _unsupported.Add(capability);
            OnCapabilityChanged();
        }

        if (modTap && !IsModTapChannelFailure(exception)) return;

        _operationSucceeded = false;
        _operationStatusOverride = null;
        OnPropertyChanged(nameof(OperationStatusText));
        ErrorText = LocalizeProtocolError(exception, capability);
    }

    private bool IsOptionalReadIdle(Exception exception) =>
        _wirelessIdle ||
        RazerHidDeviceService.IsDeferredOptionalReadFailure(exception);

    private static string LocalizeProtocolError(
        Exception exception,
        RazerHidBackendCapability? capability = null) =>
        exception is InvalidDataException && capability == RazerHidBackendCapability.DpiStagesRead
            ? AppStrings.Text("RazerHidDpiStagesMalformedResponse")
            : exception switch
            {
                RazerEndpointContentionException => AppStrings.Text("RazerHidLightingContention"),
                RazerDeviceTimeoutException { WirelessLinkDown: true } =>
                    AppStrings.Text("RazerHidDeviceWirelessIdle"),
                InvalidDataException => AppStrings.Text("RazerHidProtocolMalformedResponse"),
                NotSupportedException { InnerException: RazerCommandRejectedException } => AppStrings.Text("RazerHidProtocolQueryFailed"),
                NotSupportedException => AppStrings.Text("RazerHidProtocolUnsupported"),
                RazerDeviceTimeoutException or RazerReportMismatchException when capability is { } unanswered =>
                    AppStrings.FormatText("RazerHidCapabilityUnanswered",
                        AppStrings.Text($"RazerHidCapability{unanswered}")),
                RazerDeviceTimeoutException or RazerReportMismatchException =>
                    AppStrings.Text("RazerHidProtocolQueryFailed"),
                COMException when capability == RazerHidBackendCapability.ModTapRead => AppStrings.Text("RazerHidProtocolQueryFailed"),
                _ => $"{AppStrings.Text("RazerHidProtocolQueryFailed")} " +
                    $"{exception.GetType().Name}: {exception.Message}".TrimEnd(),
            };

    private void UpdateBasic(Func<RazerHidBasicState, RazerHidBasicState> update)
    {
        if (_basicState is not null)
        {
            _basicState = update(_basicState);
            OnBasicStateChanged();
        }
    }

    private void RefreshPollingOptions()
    {
        var rates = PollingOptions;
        if (_displayedPollingRates.SequenceEqual(rates)) return;
        _displayedPollingRates = rates.ToArray();
        _pollingOptionTexts = rates.Select(rate => $"{rate} Hz").ToArray();
        // Both pickers need the widened ladder before an 8000 Hz selection is published.
        OnPropertyChanged(nameof(PollingOptions));
        OnPropertyChanged(nameof(PollingOptionTexts));
        OnPropertyChanged(nameof(FullscreenPollingOptionTexts));
        OnPropertyChanged(nameof(FullscreenPollingVisibility));
        OnPropertyChanged(nameof(InGamePollingOptionTexts));
        OnPropertyChanged(nameof(InGamePollingVisibility));
        OnPropertyChanged(nameof(CanEditInGamePolling));
        OnPropertyChanged(nameof(CanEditInGamePollingRates));
    }

    private void OnBasicStateChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(BasicErrors));
        OnPropertyChanged(nameof(BasicVisibility));
        OnPropertyChanged(nameof(BatteryBasicVisibility));
        OnPropertyChanged(nameof(BatteryPollingVisibility));
        OnPropertyChanged(nameof(SerialVisibility));
        OnPropertyChanged(nameof(FirmwareText));
        if (_basicState is { Serial: { } serial } && WindowsHidDiscovery.IsUsableSerial(serial)) _firmwareSerial = serial;
        _firmware?.RefreshCurrentVersion(FirmwareText);
        OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        OnPropertyChanged(nameof(SerialText));
        OnPropertyChanged(nameof(SoftwareModeText));
        OnPropertyChanged(nameof(BatteryText));
        OnPropertyChanged(nameof(ChargingText));
        RefreshPollingOptions();
        OnPropertyChanged(nameof(SelectedPollingRateIndex));
        OnPropertyChanged(nameof(SelectedFullscreenPollingRateIndex));
        OnPropertyChanged(nameof(SelectedInGamePollingWiredRateIndex));
        OnPropertyChanged(nameof(SelectedInGamePollingWirelessRateIndex));
        OnPropertyChanged(nameof(PollingRateText));
        OnPropertyChanged(nameof(CanEditPolling));
        OnPropertyChanged(nameof(CanWritePolling));
        OnPropertyChanged(nameof(DpiText));
        NotifyDpiStageModeChanged();
        OnPropertyChanged(nameof(IdleTimeoutText));
        OnPropertyChanged(nameof(LowBatteryThresholdText));
        OnPropertyChanged(nameof(AutoSleepText));
        OnPropertyChanged(nameof(ChargeLimiterText));
        OnPropertyChanged(nameof(BrightnessText));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(ProtocolDetails));
        NotifyMiddlewareStateChanged();
    }

    private void OnLightingSelectionChanged()
    {
        if (!LightingZones.Contains(_selectedLightingZone))
        {
            _selectedLightingZone = LightingZones.FirstOrDefault();
            _selectedLightingEffect = DefaultLightingEffect;
            _brightnessKnown = false;
            _ledStateKnown = false;
        }
        if (!LightingEffects.Contains(_selectedLightingEffect))
            _selectedLightingEffect = DefaultLightingEffect;
        OnPropertyChanged(nameof(LightingVisibility));
        OnPropertyChanged(nameof(LightingControlsVisibility));
        OnPropertyChanged(nameof(ChromaOverrideVisibility));
        OnPropertyChanged(nameof(LightingZones));
        OnPropertyChanged(nameof(LightingZoneSelectorVisibility));
        OnPropertyChanged(nameof(LightingPowerProfileVisibility));
        OnPropertyChanged(nameof(LightingEffectVisibility));
        OnPropertyChanged(nameof(ChromaAnimationVisibility));
        OnPropertyChanged(nameof(LightingZoneOptions));
        OnPropertyChanged(nameof(SelectedLightingZoneIndex));
        OnPropertyChanged(nameof(LightingEffects));
        OnPropertyChanged(nameof(LightingEffectOptions));
        OnPropertyChanged(nameof(SelectedLightingEffectIndex));
        OnPropertyChanged(nameof(LightingRenderModeVisibility));
        OnPropertyChanged(nameof(LightingRenderModeIndex));
        OnPropertyChanged(nameof(SelectedLightingEffect));
        OnPropertyChanged(nameof(BrightnessVisibility));
        OnPropertyChanged(nameof(BrightnessWriteVisibility));
        OnPropertyChanged(nameof(BrightnessEditorVisibility));
        OnPropertyChanged(nameof(BrightnessText));
        OnPropertyChanged(nameof(CanWriteBrightness));
        OnPropertyChanged(nameof(CanEditBrightness));
        OnPropertyChanged(nameof(LedStateVisibility));
        OnPropertyChanged(nameof(LedStateWriteVisibility));
        OnPropertyChanged(nameof(LedStateEditorVisibility));
        OnPropertyChanged(nameof(LedStateReadOnlyVisibility));
        OnPropertyChanged(nameof(LedStateText));
        OnPropertyChanged(nameof(CanWriteLedState));
        OnPropertyChanged(nameof(PrimaryColorVisibility));
        OnPropertyChanged(nameof(LightingPresetVisibility));
        OnPropertyChanged(nameof(SecondaryColorVisibility));
        OnPropertyChanged(nameof(TertiaryColorVisibility));
        OnPropertyChanged(nameof(LightingSpeedVisibility));
        OnPropertyChanged(nameof(LightingWidthVisibility));
        OnPropertyChanged(nameof(MaximumLightingSpeed));
        OnPropertyChanged(nameof(LightingDirectionVisibility));
        OnPropertyChanged(nameof(LightingDirectionOptions));
        OnPropertyChanged(nameof(CanApplyLighting));
        OnPropertyChanged(nameof(LightingSaveVisibility));
        OnPropertyChanged(nameof(CanSaveLighting));
        OnPropertyChanged(nameof(CanEditLightingSettings));
        OnPropertyChanged(nameof(MouseDockModeVisibility));
        OnPropertyChanged(nameof(MouseDockModeOptions));
        OnPropertyChanged(nameof(MouseDockModeIndex));
        OnPropertyChanged(nameof(MouseDockLightingHelp));
        OnPropertyChanged(nameof(MouseDockLightingHelpVisibility));
    }

    private static string FormatZone(RazerHidLedZone zone) => AppStrings.Text($"RazerHidZone{zone}");
    private static string FormatEffect(RazerHidLightingEffect effect) => AppStrings.Text($"RazerHidEffect{effect}");

    private static bool IsSoftwareLightingEffect(RazerHidLightingEffect effect) => effect is
        RazerHidLightingEffect.SoftwareSpectrum or
        RazerHidLightingEffect.SoftwareWave or
        RazerHidLightingEffect.SoftwareFire or
        RazerHidLightingEffect.SoftwareAudioMeter or
        RazerHidLightingEffect.SoftwareWheel or
        RazerHidLightingEffect.SoftwareGradient or
        RazerHidLightingEffect.SoftwareRipple or
        RazerHidLightingEffect.SoftwareTidal or
        RazerHidLightingEffect.SoftwareRadiate or
        RazerHidLightingEffect.SoftwareChromaFile;

    private static RazerHidLightingEffect? SoftwareCounterpart(RazerHidLightingEffect effect) => effect switch
    {
        RazerHidLightingEffect.Spectrum => RazerHidLightingEffect.SoftwareSpectrum,
        RazerHidLightingEffect.Wave => RazerHidLightingEffect.SoftwareWave,
        RazerHidLightingEffect.Wheel => RazerHidLightingEffect.SoftwareWheel,
        _ => null,
    };

    private static RazerHidLightingEffect? NativeCounterpart(RazerHidLightingEffect effect) => effect switch
    {
        RazerHidLightingEffect.SoftwareSpectrum => RazerHidLightingEffect.Spectrum,
        RazerHidLightingEffect.SoftwareWave => RazerHidLightingEffect.Wave,
        RazerHidLightingEffect.SoftwareWheel => RazerHidLightingEffect.Wheel,
        _ => null,
    };

    private static int IndexOf<T>(IReadOnlyList<T> values, T value)
    {
        for (var index = 0; index < values.Count; index++)
        {
            if (EqualityComparer<T>.Default.Equals(values[index], value)) return index;
        }
        return -1;
    }

    private void OnCapabilityChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(ProtocolTotalCount));
        OnPropertyChanged(nameof(ProtocolDetails));
        OnPropertyChanged(nameof(CanWrite));
        OnPropertyChanged(nameof(CanReadAnalogSnapTap));
        OnPropertyChanged(nameof(CanApplyAnalogSnapTap));
        OnPropertyChanged(nameof(MappingVisibility));
        OnPropertyChanged(nameof(KeyEditorVisibility));
        OnPropertyChanged(nameof(BasicVisibility));
        OnPropertyChanged(nameof(FirmwareVisibility));
        OnPropertyChanged(nameof(SerialVisibility));
        OnPropertyChanged(nameof(SoftwareModeVisibility));
        OnPropertyChanged(nameof(BatteryVisibility));
        OnPropertyChanged(nameof(BatteryBasicVisibility));
        OnPropertyChanged(nameof(BatteryPollingVisibility));
        OnPropertyChanged(nameof(BatteryPercentVisibility));
        OnPropertyChanged(nameof(ChargingVisibility));
        OnPropertyChanged(nameof(PollingVisibility));
        OnPropertyChanged(nameof(PollingReadVisibility));
        OnPropertyChanged(nameof(PollingWriteVisibility));
        OnPropertyChanged(nameof(CanEditPolling));
        OnPropertyChanged(nameof(CanWritePolling));
        OnPropertyChanged(nameof(FullscreenPollingVisibility));
        OnPropertyChanged(nameof(CanEditFullscreenPolling));
        OnPropertyChanged(nameof(InGamePollingVisibility));
        OnPropertyChanged(nameof(CanEditInGamePolling));
        OnPropertyChanged(nameof(CanEditInGamePollingRates));
        OnPropertyChanged(nameof(DpiVisibility));
        OnPropertyChanged(nameof(DpiWriteVisibility));
        OnPropertyChanged(nameof(CanEditDpi));
        OnPropertyChanged(nameof(CanWriteDpi));
        OnPropertyChanged(nameof(DpiStagesVisibility));
        OnPropertyChanged(nameof(DpiStagesWriteVisibility));
        OnPropertyChanged(nameof(CanEditDpiStages));
        OnPropertyChanged(nameof(CanWriteDpiStages));
        NotifyDpiStageModeChanged();
        OnPropertyChanged(nameof(PowerVisibility));
        OnPropertyChanged(nameof(PowerIdleVisibility));
        OnPropertyChanged(nameof(PowerSleepVisibility));
        OnPropertyChanged(nameof(PowerIndicatorsVisibility));
        OnPropertyChanged(nameof(IdleVisibility));
        OnPropertyChanged(nameof(IdleWriteVisibility));
        OnPropertyChanged(nameof(LowBatteryVisibility));
        OnPropertyChanged(nameof(LowBatteryWriteVisibility));
        OnPropertyChanged(nameof(BrightnessVisibility));
        OnPropertyChanged(nameof(BrightnessWriteVisibility));
        OnPropertyChanged(nameof(LedStateVisibility));
        OnPropertyChanged(nameof(LedStateWriteVisibility));
        OnPropertyChanged(nameof(CanEditIdle));
        OnPropertyChanged(nameof(CanWriteIdle));
        OnPropertyChanged(nameof(CanEditLowBattery));
        OnPropertyChanged(nameof(CanWriteLowBattery));
        OnPropertyChanged(nameof(CanEditBrightness));
        OnPropertyChanged(nameof(CanWriteBrightness));
        OnPropertyChanged(nameof(CanWriteLedState));
        OnPropertyChanged(nameof(ReactiveTriggerVisibility));
        OnPropertyChanged(nameof(CanTriggerReactive));
        OnPropertyChanged(nameof(MatrixVisibility));
        OnPropertyChanged(nameof(LightingVisibility));
        OnPropertyChanged(nameof(LightingControlsVisibility));
        OnPropertyChanged(nameof(ChromaOverrideVisibility));
        OnPropertyChanged(nameof(LightingZoneSelectorVisibility));
        OnPropertyChanged(nameof(LightingSaveVisibility));
        OnPropertyChanged(nameof(CanApplyMatrix));
        OnPropertyChanged(nameof(CanApplyLighting));
        OnPropertyChanged(nameof(CanSaveLighting));
        OnPropertyChanged(nameof(CanEditLightingSettings));
        OnPropertyChanged(nameof(ScrollVisibility));
        OnPropertyChanged(nameof(LightingPowerVisibility));
        OnPropertyChanged(nameof(CanEditLightingPower));
        OnPropertyChanged(nameof(ScrollModeVisibility));
        OnPropertyChanged(nameof(ScrollModeWriteVisibility));
        OnPropertyChanged(nameof(ScrollAccelerationVisibility));
        OnPropertyChanged(nameof(ScrollAccelerationWriteVisibility));
        OnPropertyChanged(nameof(SmartReelVisibility));
        OnPropertyChanged(nameof(SmartReelWriteVisibility));
        OnPropertyChanged(nameof(SmartReelThresholdVisibility));
        OnPropertyChanged(nameof(SmartReelThresholdWriteVisibility));
        OnPropertyChanged(nameof(ScrollFreeNotchedModeVisibility));
        OnPropertyChanged(nameof(ScrollFreeNotchedModeWriteVisibility));
        OnPropertyChanged(nameof(ScrollAccelerationLevelVisibility));
        OnPropertyChanged(nameof(ScrollAccelerationLevelWriteVisibility));
        NotifyMiddlewareStateChanged();
        OnPropertyChanged(nameof(CanEditScrollFreeNotched));
        OnPropertyChanged(nameof(CanWriteScrollFreeNotched));
        OnPropertyChanged(nameof(CanEditScrollAccelerationLevel));
        OnPropertyChanged(nameof(CanWriteScrollAccelerationLevel));
        OnPropertyChanged(nameof(CanEditScrollMode));
        OnPropertyChanged(nameof(CanWriteScrollMode));
        OnPropertyChanged(nameof(CanEditScrollAcceleration));
        OnPropertyChanged(nameof(CanWriteScrollAcceleration));
        OnPropertyChanged(nameof(CanEditSmartReel));
        OnPropertyChanged(nameof(CanWriteSmartReel));
        OnPropertyChanged(nameof(CanEditSmartReelThreshold));
        OnPropertyChanged(nameof(CanWriteSmartReelThreshold));
        RebuildScrollWheelModeChoices();
        OnPropertyChanged(nameof(CanEditScrollWheelMode));
        OnPropertyChanged(nameof(CanApplyScrollWheelMode));
        OnPropertyChanged(nameof(KeyswitchVisibility));
        OnPropertyChanged(nameof(SmartDimmingVisibility));
        OnPropertyChanged(nameof(CanApplySmartDimming));
        OnPropertyChanged(nameof(CanEditSmartDimming));
        OnPropertyChanged(nameof(SmartDimmingHardwareText));
        OnPropertyChanged(nameof(KeyswitchWriteVisibility));
        OnPropertyChanged(nameof(CanEditKeyswitch));
        OnPropertyChanged(nameof(CanWriteKeyswitch));
        OnPropertyChanged(nameof(FnPrimaryVisibility));
        OnPropertyChanged(nameof(CanSetFnPrimary));
        OnPropertyChanged(nameof(HyperPollingVisibility));
        OnPropertyChanged(nameof(HyperPollingIndicatorVisibility));
        OnPropertyChanged(nameof(HyperPollingPairVisibility));
        OnPropertyChanged(nameof(HyperPollingUnpairVisibility));
        OnPropertyChanged(nameof(CanUseHyperPolling));
        OnPropertyChanged(nameof(CanSetHyperPollingIndicator));
        OnPropertyChanged(nameof(CanPairHyperPolling));
        OnPropertyChanged(nameof(CanUnpairHyperPolling));
        OnPropertyChanged(nameof(WirelessVisibility));
        OnPropertyChanged(nameof(WirelessWriteVisibility));
        OnPropertyChanged(nameof(CanEditWireless));
        OnPropertyChanged(nameof(CanRefreshWireless));
        OnPropertyChanged(nameof(CanUnpairWireless));
        OnPropertyChanged(nameof(KnobVisibility));
        OnPropertyChanged(nameof(KnobWriteVisibility));
        OnPropertyChanged(nameof(CanEditKnob));
        OnPropertyChanged(nameof(CanApplyKnob));
        OnPropertyChanged(nameof(GameModeVisibility));
        OnPropertyChanged(nameof(GameModeWriteVisibility));
        OnPropertyChanged(nameof(CanEditGameMode));
        OnPropertyChanged(nameof(ModTapVisibility));
        OnPropertyChanged(nameof(CanReadModTap));
        OnPropertyChanged(nameof(CanEditModTap));
        OnPropertyChanged(nameof(AnalogKeyVisibility));
        OnPropertyChanged(nameof(AnalogKeyWriteVisibility));
        OnPropertyChanged(nameof(CanEditAnalogKey));
        OnPropertyChanged(nameof(AnalogJoystickVisibility));
        OnPropertyChanged(nameof(AnalogJoystickWriteVisibility));
        OnPropertyChanged(nameof(CanEditAnalogJoystick));
        OnPropertyChanged(nameof(CanApplyAnalogJoystick));
        OnPropertyChanged(nameof(OledVisibility));
        OnPropertyChanged(nameof(OledWriteVisibility));
        OnPropertyChanged(nameof(CanEditOled));
        NotifyCalibrationChanged();
        OnLightingSelectionChanged();
    }
    private static RazerHidColor ToRazerHidColor(Color color) => new(color.R, color.G, color.B);
    private static Color ToColor(RazerHidColor color) => Color.FromArgb(255, color.Red, color.Green, color.Blue);

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        if (propertyName == nameof(ErrorText)) OnPropertyChanged(nameof(HasError));
        return true;
    }

    private void SetBusy(ref bool field, bool value, string dependentProperty, [CallerMemberName] string? propertyName = null)
    {
        if (SetField(ref field, value, propertyName))
        {
            OnPropertyChanged(dependentProperty);
        }
    }

    private void SetBusy(ref bool field, bool value, string canEditProperty, string canWriteProperty, [CallerMemberName] string? propertyName = null)
    {
        if (SetField(ref field, value, propertyName))
        {
            OnPropertyChanged(canEditProperty);
            OnPropertyChanged(canWriteProperty);
        }
    }

    private void SetBusy(
        ref bool field,
        bool value,
        string canEditProperty,
        string canApplyProperty,
        string canCreateProperty,
        string canDeleteProperty,
        string canResetProperty,
        [CallerMemberName] string? propertyName = null)
    {
        if (SetField(ref field, value, propertyName))
        {
            OnPropertyChanged(canEditProperty);
            OnPropertyChanged(canApplyProperty);
            OnPropertyChanged(canCreateProperty);
            OnPropertyChanged(canDeleteProperty);
            OnPropertyChanged(canResetProperty);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        if (propertyName == nameof(OperationStatusText))
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(OperationStatusVisibility)));
    }

    /// <summary>
    /// Re-evaluates every binding after a low-frequency state change. High-frequency
    /// paths (lighting frames, polling) must keep notifying individual properties.
    /// </summary>
    private void NotifyStateChanged() => OnPropertyChanged(string.Empty);
}

internal sealed class RazerHidProfileSaveException(string message) : IOException(message);
