namespace OpenSynapse.Core.Devices;

public static class RazerDeviceTelemetryMerge
{
    /// <summary>
    /// A sleeping Viper stops answering every read. Keep the last confirmed values so
    /// diagnostics do not turn a live mouse into six "not read" rows between wake-ups.
    /// </summary>
    public static RazerDeviceTelemetry KeepLastViperValues(
        RazerDeviceTelemetry telemetry,
        RazerDeviceTelemetry? previous) =>
        telemetry.ViperWirelessLinkDown && previous is not null
            ? telemetry with
            {
                ViperBatteryPercent = telemetry.ViperBatteryPercent ?? previous.ViperBatteryPercent,
                ViperPollingRateHertz = telemetry.ViperPollingRateHertz ?? previous.ViperPollingRateHertz,
                ViperDpiX = telemetry.ViperDpiX ?? previous.ViperDpiX,
                ViperDpiY = telemetry.ViperDpiY ?? previous.ViperDpiY,
                ViperIdleSeconds = telemetry.ViperIdleSeconds ?? previous.ViperIdleSeconds,
                ViperDpiStages = telemetry.ViperDpiStages ?? previous.ViperDpiStages,
                ViperLowBatteryThresholdRaw =
                    telemetry.ViperLowBatteryThresholdRaw ?? previous.ViperLowBatteryThresholdRaw,
            }
            : telemetry;

    /// <summary>
    /// A lighting pump in another process can own the Blade feature-report slot for
    /// minutes. The page must not turn every confirmed value into "not read" on
    /// each retry; keep the last successful Blade read and surface the contention
    /// through the error list instead. Tachometer samples are instantaneous:
    /// leave each missing reading null even when the settings are retained.
    /// </summary>
    public static RazerDeviceTelemetry KeepLastBladeValues(
        RazerDeviceTelemetry telemetry,
        RazerDeviceTelemetry? previous)
    {
        if (telemetry.BladeHidContended && previous is not null && SameBlade(telemetry, previous))
        {
            if (telemetry.BladeSupport is { Rejected.Count: > 0 } support && support != previous.BladeSupport)
                previous = ApplyBladeSupport(previous, support);
            return telemetry with
            {
                BladeKeyboardBrightness =
                    telemetry.BladeKeyboardBrightness ?? previous.BladeKeyboardBrightness,
                BladePerformanceMode = telemetry.BladePerformanceModeConflict ? null :
                    telemetry.BladePerformanceMode ?? previous.BladePerformanceMode,
                BladeFanMode = telemetry.BladeFanModeConflict || telemetry.BladeFanModeRaw.HasValue ? null :
                    telemetry.BladeFanMode ?? previous.BladeFanMode,
                BladeFanModeRaw = telemetry.BladeFanModeConflict || telemetry.BladeFanMode.HasValue ? null :
                    telemetry.BladeFanModeRaw ?? previous.BladeFanModeRaw,
                BladeFanTargetRpm =
                    telemetry.BladeFanTargetRpm ?? previous.BladeFanTargetRpm,
                BladeChargeLimitPercent =
                    telemetry.BladeChargeLimitPercent ?? previous.BladeChargeLimitPercent,
                BladeCpuBoostMode =
                    telemetry.BladeCpuBoostMode ?? previous.BladeCpuBoostMode,
                BladeGpuBoostMode =
                    telemetry.BladeGpuBoostMode ?? previous.BladeGpuBoostMode,
                BladeMaxFanMode =
                    telemetry.BladeMaxFanMode ?? previous.BladeMaxFanMode,
                BladeAdvancedFanCpuModeRaw =
                    telemetry.BladeAdvancedFanCpuModeRaw ?? previous.BladeAdvancedFanCpuModeRaw,
                BladeAdvancedFanGpuModeRaw =
                    telemetry.BladeAdvancedFanGpuModeRaw ?? previous.BladeAdvancedFanGpuModeRaw,
                BladeLogoMode =
                    telemetry.BladeLogoMode ?? previous.BladeLogoMode,
                BladeLogoEffectRaw =
                    telemetry.BladeLogoEffectRaw ?? previous.BladeLogoEffectRaw,
                BladeGameMode =
                    telemetry.BladeGameMode ?? previous.BladeGameMode,
                BladeGamingModeWritable =
                    telemetry.BladeGamingModeWritable || previous.BladeGamingModeWritable,
                BladeStartupAnimationEnabled =
                    telemetry.BladeStartupAnimationEnabled ?? previous.BladeStartupAnimationEnabled,
                BladeNativeDisplayMode =
                    telemetry.BladeNativeDisplayMode ?? previous.BladeNativeDisplayMode,
                BladeSkuHardwareConfiguration =
                    telemetry.BladeSkuHardwareConfiguration ?? previous.BladeSkuHardwareConfiguration,
                BladeOneTimeFullChargeEnabled =
                    telemetry.BladeOneTimeFullChargeEnabled ?? previous.BladeOneTimeFullChargeEnabled,
                BladeLocalDimmingEnabled =
                    telemetry.BladeLocalDimmingEnabled ?? previous.BladeLocalDimmingEnabled,
                BladeCpuPowerBoostEnabled =
                    telemetry.BladeCpuPowerBoostEnabled ?? previous.BladeCpuPowerBoostEnabled,
                BladeKeyboardEffect =
                    telemetry.BladeKeyboardEffect ?? previous.BladeKeyboardEffect,
                BladeFnKeyMultimediaPrimary =
                    telemetry.BladeFnKeyMultimediaPrimary ?? previous.BladeFnKeyMultimediaPrimary,
                BladeMcuVersion =
                    telemetry.BladeMcuVersion ?? previous.BladeMcuVersion,
                BladeAdapterPower =
                    telemetry.BladeAdapterPower ?? previous.BladeAdapterPower,
                BladeAutoSleepEnabled =
                    telemetry.BladeAutoSleepEnabled ?? previous.BladeAutoSleepEnabled,
                BladeTimeToDim =
                    telemetry.BladeTimeToDim ?? previous.BladeTimeToDim,
                BladeIndicatorLedEnabled =
                    telemetry.BladeIndicatorLedEnabled ?? previous.BladeIndicatorLedEnabled,
                BladeGpuCardDetection =
                    telemetry.BladeGpuCardDetection ?? previous.BladeGpuCardDetection,
                BladeAutoSleepWritable =
                    telemetry.BladeAutoSleepWritable || previous.BladeAutoSleepWritable,
                BladeTimeToDimWritable =
                    telemetry.BladeTimeToDimWritable || previous.BladeTimeToDimWritable,
                BladeIndicatorLedWritable =
                    telemetry.BladeIndicatorLedWritable || previous.BladeIndicatorLedWritable,
                BladeGpuCardDetectionWritable =
                    telemetry.BladeGpuCardDetectionWritable || previous.BladeGpuCardDetectionWritable,
                BladeFanRange =
                    telemetry.BladeFanRange ?? previous.BladeFanRange,
            };
        }
        return telemetry;
    }

    private static bool SameBlade(RazerDeviceTelemetry telemetry, RazerDeviceTelemetry previous) =>
        telemetry.BladeSupport is null || previous.BladeSupport is null ||
        telemetry.BladeSupport.Matches(previous.BladeSupport.Device);

    // A retained value is evidence for a missed sample, never for a rejected command.
    // Copy the declaration set so the full snapshot used by profiles stays intact.
    public static RazerDeviceTelemetry ApplyBladeSupport(RazerDeviceTelemetry telemetry, BladeReadSupport support)
    {
        var rejected = support.Rejected;
        var id = support.Device.Id;
        var declarations = telemetry.DeclaredCapabilities;
        if (declarations?.GetValueOrDefault(id) is { } declared && declared.Overlaps(rejected))
        {
            declarations = new Dictionary<string, IReadOnlySet<string>>(declarations, StringComparer.OrdinalIgnoreCase)
            {
                [id] = declared.Where(key => !rejected.Contains(key)).ToHashSet(StringComparer.OrdinalIgnoreCase),
            };
        }

        var thermal = rejected.Contains(CapabilityIds.ThermalStateGet);
        var power = rejected.Contains(CapabilityIds.PowerModeGet);
        var boost = rejected.Contains(CapabilityIds.BoostGet);
        return telemetry with
        {
            BladeSupport = support,
            DeclaredCapabilities = declarations,
            CapabilitySummaries = null,
            BladeKeyboardBrightness = rejected.Contains(CapabilityIds.KeyboardBrightnessGet) ? null : telemetry.BladeKeyboardBrightness,
            BladeKeyboardEffect = rejected.Contains(CapabilityIds.KeyboardEffectGet) ? null : telemetry.BladeKeyboardEffect,
            BladePerformanceMode = thermal ? null : telemetry.BladePerformanceMode,
            BladeFanMode = thermal ? null : telemetry.BladeFanMode,
            BladeFanModeRaw = thermal ? null : telemetry.BladeFanModeRaw,
            BladeFanTargetRpm = rejected.Contains(CapabilityIds.FanTargetGet) ? null : telemetry.BladeFanTargetRpm,
            BladeGameMode = rejected.Contains(CapabilityIds.GamingModeGet) ? null : telemetry.BladeGameMode,
            BladeChargeLimitPercent = rejected.Contains(CapabilityIds.ChargeLimitGet) ? null : telemetry.BladeChargeLimitPercent,
            BladeCpuBoostMode = boost ? null : telemetry.BladeCpuBoostMode,
            BladeGpuBoostMode = boost ? null : telemetry.BladeGpuBoostMode,
            BladeOneTimeFullChargeEnabled = power ? null : telemetry.BladeOneTimeFullChargeEnabled,
            BladeMaxFanMode = power ? null : telemetry.BladeMaxFanMode,
            BladeCpuPowerBoostEnabled = power ? null : telemetry.BladeCpuPowerBoostEnabled,
            BladeLocalDimmingEnabled = power ? null : telemetry.BladeLocalDimmingEnabled,
            BladeAdapterPower = rejected.Contains(CapabilityIds.AdapterPowerGet) ? null : telemetry.BladeAdapterPower,
        };
    }

    /// <summary>
    /// While the display is off the lighting rows are deliberately not read.
    /// Keep the last confirmed values for the detail text; the suspended flag
    /// still controls the neutral status.
    /// </summary>
    public static RazerDeviceTelemetry KeepSuspendedBladeLighting(
        RazerDeviceTelemetry telemetry,
        RazerDeviceTelemetry? previous) =>
        (telemetry.BladeLightingSuspended || telemetry.BladeLightingHardwareControlDisabled) &&
        previous is not null && SameBlade(telemetry, previous)
            ? telemetry with
            {
                BladeKeyboardBrightness =
                    telemetry.BladeKeyboardBrightness ?? previous.BladeKeyboardBrightness,
                BladeKeyboardEffect =
                    telemetry.BladeKeyboardEffect ?? previous.BladeKeyboardEffect,
                BladeLogoMode =
                    telemetry.BladeLogoMode ?? previous.BladeLogoMode,
                BladeLogoEffectRaw =
                    telemetry.BladeLogoEffectRaw ?? previous.BladeLogoEffectRaw,
                BladeStartupAnimationEnabled =
                    telemetry.BladeStartupAnimationEnabled ?? previous.BladeStartupAnimationEnabled,
                BladeIndicatorLedEnabled =
                    telemetry.BladeIndicatorLedEnabled ?? previous.BladeIndicatorLedEnabled,
            }
            : telemetry;

    /// <summary>
    /// Recompute the per-device availability counters after values were carried
    /// over. The descriptors stay in the application layer; this only consumes them.
    /// </summary>
    public static RazerDeviceTelemetry RecalculateCapabilitySummaries(
        RazerDeviceTelemetry telemetry,
        IReadOnlyList<DeviceDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(telemetry);
        ArgumentNullException.ThrowIfNull(descriptors);
        if (telemetry.CapabilitySummaries is null)
        {
            return telemetry;
        }

        var summaries = new Dictionary<string, DeviceCapabilitySummary>(
            telemetry.CapabilitySummaries,
            StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in descriptors)
        {
            if (!summaries.ContainsKey(descriptor.Id))
            {
                continue;
            }

            var declared = telemetry.DeclaredCapabilities?.GetValueOrDefault(descriptor.Id);
            summaries[descriptor.Id] =
                DeviceCapabilitySummaryCalculator.Calculate(descriptor, telemetry, declared);
        }

        return telemetry with { CapabilitySummaries = summaries };
    }
}
