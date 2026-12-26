using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Core.Profiles;

public static partial class ProfileResolver
{
    private static BladeProfileSettings ResolveBlade(
        BladeProfileSettings? global,
        BladeProfileSettings? device,
        BladeProfileSettings? power,
        PowerProfileOverrides? lightingFallback = null)
    {
        var cpuPower = CpuPowerLimitProfile.Read(power)
            ?? CpuPowerLimitProfile.Read(device)
            ?? CpuPowerLimitProfile.Read(global);
        return new BladeProfileSettings
        {
            KeyboardBrightness = power?.KeyboardBrightness ??
                device?.KeyboardBrightness ??
                global?.KeyboardBrightness ??
                lightingFallback?.Blade.KeyboardBrightness,
            PerformanceMode = First(power?.PerformanceMode, device?.PerformanceMode, global?.PerformanceMode),
            FanControlMode = First(power?.FanControlMode, device?.FanControlMode, global?.FanControlMode),
            FanMode = First(power?.FanMode, device?.FanMode, global?.FanMode),
            FanTargetRpm = First(power?.FanTargetRpm, device?.FanTargetRpm, global?.FanTargetRpm),
            FanCurve = (power?.FanCurve ?? device?.FanCurve ?? global?.FanCurve)?.Clone(),
            ChargeLimitPercent = First(power?.ChargeLimitPercent, device?.ChargeLimitPercent, global?.ChargeLimitPercent),
            RefreshRateHertz = First(power?.RefreshRateHertz, device?.RefreshRateHertz, global?.RefreshRateHertz),
            MaxFanMode = First(power?.MaxFanMode, device?.MaxFanMode, global?.MaxFanMode),
            CpuBoostMode = First(power?.CpuBoostMode, device?.CpuBoostMode, global?.CpuBoostMode),
            GpuBoostMode = First(power?.GpuBoostMode, device?.GpuBoostMode, global?.GpuBoostMode),
            LogoMode = power?.LogoMode ??
                device?.LogoMode ??
                global?.LogoMode ??
                lightingFallback?.Blade.LogoMode,
            GamingModeEnabled = First(
                power?.GamingModeEnabled,
                device?.GamingModeEnabled,
                global?.GamingModeEnabled),
            SnapTapEnabled = First(power?.SnapTapEnabled, device?.SnapTapEnabled, global?.SnapTapEnabled),
            MappingPreset = power?.MappingPreset ?? device?.MappingPreset ?? global?.MappingPreset,
            LightingEnabled = power?.LightingEnabled ??
                device?.LightingEnabled ??
                global?.LightingEnabled ??
                lightingFallback?.Blade.LightingEnabled,
            ChromaOverrideEnabled = power?.ChromaOverrideEnabled ??
                device?.ChromaOverrideEnabled ??
                global?.ChromaOverrideEnabled ??
                lightingFallback?.Blade.ChromaOverrideEnabled,
            DisplayBrightnessPercent = First(
                power?.DisplayBrightnessPercent,
                device?.DisplayBrightnessPercent,
                global?.DisplayBrightnessPercent),
            StartupAnimationEnabled = First(
                power?.StartupAnimationEnabled,
                device?.StartupAnimationEnabled,
                global?.StartupAnimationEnabled),
            AutoSleepSeconds = First(power?.AutoSleepSeconds, device?.AutoSleepSeconds, global?.AutoSleepSeconds),
            TimeToDimSeconds = First(power?.TimeToDimSeconds, device?.TimeToDimSeconds, global?.TimeToDimSeconds),
            IndicatorLedEnabled = First(
                power?.IndicatorLedEnabled,
                device?.IndicatorLedEnabled,
                global?.IndicatorLedEnabled),
            GpuCardDetectionEnabled = First(
                power?.GpuCardDetectionEnabled,
                device?.GpuCardDetectionEnabled,
                global?.GpuCardDetectionEnabled),
            NativeDisplayModeEnabled = First(
                power?.NativeDisplayModeEnabled,
                device?.NativeDisplayModeEnabled,
                global?.NativeDisplayModeEnabled),
            LocalDimmingEnabled = First(
                power?.LocalDimmingEnabled,
                device?.LocalDimmingEnabled,
                global?.LocalDimmingEnabled),
            CpuPowerBoostMode = First(
                power?.CpuPowerBoostMode,
                device?.CpuPowerBoostMode,
                global?.CpuPowerBoostMode),
            GpuCoreClockOffsetMhz = First(
                power?.GpuCoreClockOffsetMhz,
                device?.GpuCoreClockOffsetMhz,
                global?.GpuCoreClockOffsetMhz),
            GpuMemoryClockOffsetMhz = First(
                power?.GpuMemoryClockOffsetMhz,
                device?.GpuMemoryClockOffsetMhz,
                global?.GpuMemoryClockOffsetMhz),
            GpuCoreClockLimitMhz = First(
                power?.GpuCoreClockLimitMhz,
                device?.GpuCoreClockLimitMhz,
                global?.GpuCoreClockLimitMhz),
            CpuCurveOffset = First(power?.CpuCurveOffset, device?.CpuCurveOffset, global?.CpuCurveOffset),
            CpuPowerLimitPl1Watts = cpuPower is { IsAuto: false } pl ? pl.Pl1Watts
                : cpuPower is { IsAuto: true } ? 0 : null,
            CpuPowerLimitPl2Watts = cpuPower is { IsAuto: false } pl2 ? pl2.Pl2Watts
                : cpuPower is { IsAuto: true } ? 0 : null,
            CpuPowerXtu = cpuPower?.Xtu,
        };
    }

    public static bool HasDpi(MouseProfileSettings? settings) =>
        settings is { DpiStages: not null } or { DpiX: not null, DpiY: not null };

    public static MouseDpiReplayKind GetMouseDpiReplay(ProfileDocument document, PowerSourceKind? previous,
        PowerSourceKind current, bool explicitApply, bool resuming)
    {
        if (explicitApply) return MouseDpiReplayKind.Explicit;
        if (previous is null) return MouseDpiReplayKind.Startup;
        if (current != previous && document.Profiles.TryGetValue(document.ActiveProfileName, out var profile))
        {
            // Leaving a power-specific override restores the base setting. Unrelated
            // power events (including plugging in a cable) must not reset the mouse.
            bool OverridesDpi(PowerSourceKind source) => HasDpi(source switch
            {
                PowerSourceKind.FullPowerAdapter => profile.PluggedIn?.Viper,
                PowerSourceKind.LowPowerAdapter => profile.LowPowerAdapter?.Viper,
                PowerSourceKind.Battery => profile.OnBattery?.Viper,
                _ => null,
            });
            if (OverridesDpi(previous.Value) || OverridesDpi(current)) return MouseDpiReplayKind.Power;
        }
        return resuming ? MouseDpiReplayKind.Wake : MouseDpiReplayKind.Reconnect;
    }

    public static (int X, int Y)? GetDpiTarget(MouseProfileSettings settings)
    {
        if (settings.DpiStages is not { SynchronizeActiveDpi: true } table)
            return settings is { DpiX: int x, DpiY: int y } ? (x, y) : null;

        // Never fall back to an old fixed DPI if the synchronized stage is invalid.
        var index = table.ActiveStage - 1;
        return index >= 0 && index < table.Stages.Count &&
            table.Stages[index] is { X: > 0, Y: > 0 } row && row.Number == table.ActiveStage
            ? (row.X, row.Y) : null;
    }

    public static MouseProfileSettings ResolveMouse(
        MouseProfileSettings? global,
        MouseProfileSettings? device,
        MouseProfileSettings? power)
    {
        // The table and its optional live override are one setting. A legacy table-only
        // profile must not acquire an unrelated fixed DPI from a less specific scope.
        var dpi = HasDpi(power) ? power : HasDpi(device) ? device : global;
        return new MouseProfileSettings
        {
            DpiX = dpi?.DpiX,
            DpiY = dpi?.DpiY,
            DynamicSensitivity = (power?.DynamicSensitivity ?? device?.DynamicSensitivity ?? global?.DynamicSensitivity)?.Clone(),
            PollingRateHertz = First(power?.PollingRateHertz, device?.PollingRateHertz, global?.PollingRateHertz),
            FullscreenPollingRateHertz = First(
                power?.FullscreenPollingRateHertz,
                device?.FullscreenPollingRateHertz,
                global?.FullscreenPollingRateHertz),
            InGamePollingRateEnabled = First(
                power?.InGamePollingRateEnabled,
                device?.InGamePollingRateEnabled,
                global?.InGamePollingRateEnabled),
            InGamePollingRateWiredHertz = First(
                power?.InGamePollingRateWiredHertz,
                device?.InGamePollingRateWiredHertz,
                global?.InGamePollingRateWiredHertz),
            InGamePollingRateWirelessHertz = First(
                power?.InGamePollingRateWirelessHertz,
                device?.InGamePollingRateWirelessHertz,
                global?.InGamePollingRateWirelessHertz),
            IdleSeconds = First(power?.IdleSeconds, device?.IdleSeconds, global?.IdleSeconds),
            LowBatteryThresholdPercent = First(
                power?.LowBatteryThresholdPercent,
                device?.LowBatteryThresholdPercent,
                global?.LowBatteryThresholdPercent),
            AutoSleepSeconds = First(power?.AutoSleepSeconds, device?.AutoSleepSeconds, global?.AutoSleepSeconds),
            ChargeLimitPercent = First(power?.ChargeLimitPercent, device?.ChargeLimitPercent, global?.ChargeLimitPercent),
            BatteryChemistry = First(power?.BatteryChemistry, device?.BatteryChemistry, global?.BatteryChemistry),
            ScrollMode = power?.ScrollMode ?? device?.ScrollMode ?? global?.ScrollMode,
            ScrollModeMask = First(power?.ScrollModeMask, device?.ScrollModeMask, global?.ScrollModeMask),
            ScrollFreeNotched = First(power?.ScrollFreeNotched, device?.ScrollFreeNotched, global?.ScrollFreeNotched),
            ScrollAccelerationEnabled = First(
                power?.ScrollAccelerationEnabled,
                device?.ScrollAccelerationEnabled,
                global?.ScrollAccelerationEnabled),
            ScrollAccelerationLevel = First(
                power?.ScrollAccelerationLevel,
                device?.ScrollAccelerationLevel,
                global?.ScrollAccelerationLevel),
            SmartReelEnabled = First(power?.SmartReelEnabled, device?.SmartReelEnabled, global?.SmartReelEnabled),
            SmartReelThreshold = First(
                power?.SmartReelThreshold,
                device?.SmartReelThreshold,
                global?.SmartReelThreshold),
            ActiveOnboardProfileId = First(
                power?.ActiveOnboardProfileId,
                device?.ActiveOnboardProfileId,
                global?.ActiveOnboardProfileId),
            HapticScrollLevel = First(
                power?.HapticScrollLevel,
                device?.HapticScrollLevel,
                global?.HapticScrollLevel),
            HapticScroll = ResolveHapticScroll(global, device, power),
            HapticBrowserMode = ResolveHapticBrowserMode(global, device, power),
            HapticProfileId = First(power?.HapticProfileId, device?.HapticProfileId, global?.HapticProfileId),
            PowerPlan = power?.PowerPlan ?? device?.PowerPlan ?? global?.PowerPlan,
            SmartIlluminationEnabled = First(
                power?.SmartIlluminationEnabled,
                device?.SmartIlluminationEnabled,
                global?.SmartIlluminationEnabled),
            SmartDimming = ResolveSmartDimming(global, device, power),
            LightingPower = (power?.LightingPower ?? device?.LightingPower ?? global?.LightingPower)?.Clone(),
            SleepTimeoutSeconds = First(
                power?.SleepTimeoutSeconds,
                device?.SleepTimeoutSeconds,
                global?.SleepTimeoutSeconds),
            SnapTapEnabled = First(power?.SnapTapEnabled, device?.SnapTapEnabled, global?.SnapTapEnabled),
            DebounceMilliseconds = First(
                power?.DebounceMilliseconds,
                device?.DebounceMilliseconds,
                global?.DebounceMilliseconds),
            HapticMode = First(power?.HapticMode, device?.HapticMode, global?.HapticMode),
            HapticAccelerationLevel = First(
                power?.HapticAccelerationLevel,
                device?.HapticAccelerationLevel,
                global?.HapticAccelerationLevel),
            HapticMaskTime = First(power?.HapticMaskTime, device?.HapticMaskTime, global?.HapticMaskTime),
            HapticLevel = First(power?.HapticLevel, device?.HapticLevel, global?.HapticLevel),
            DpiStages = dpi?.DpiStages?.Clone(),
            ButtonAssignments = (power?.ButtonAssignments ??
                device?.ButtonAssignments ??
                global?.ButtonAssignments)?.Select(assignment => assignment.Clone()).ToList(),
            ButtonMappings = CloneMappings(power?.ButtonMappings ?? device?.ButtonMappings ?? global?.ButtonMappings),
        };
    }

    private static HapticScrollProfile? ResolveHapticScroll(params MouseProfileSettings?[] scopes)
    {
        HapticScrollProfile? result = null;
        foreach (var scope in scopes)
        {
            if (scope?.HapticScroll is { } full) result = full.Clone();
            else if (scope?.HapticScrollLevel is { } level && result is not null) result.ActiveStage = checked((byte)level);
        }
        return result;
    }

    private static MouseSmartDimmingProfile? ResolveSmartDimming(params MouseProfileSettings?[] scopes)
    {
        MouseSmartDimmingProfile? result = null;
        foreach (var scope in scopes)
        {
            if (scope?.SmartDimming is { } value)
            {
                result = value.Clone();
            }
        }
        return result;
    }

    private static MouseHapticBrowserModeProfile? ResolveHapticBrowserMode(params MouseProfileSettings?[] scopes)
    {
        MouseHapticBrowserModeProfile? result = null;
        foreach (var scope in scopes)
        {
            if (scope?.HapticBrowserMode is not { } value)
            {
                continue;
            }

            result ??= new();
            result.Enabled = value.Enabled;
            result.HighResolutionScrolling = value.HighResolutionScrolling;
            result.ApplicationPaths = [.. value.ApplicationPaths];
        }
        return result;
    }

    private static KeyboardProfileSettings ResolveKeyboard(
        KeyboardProfileSettings? global,
        KeyboardProfileSettings? device,
        KeyboardProfileSettings? power,
        PowerProfileOverrides? lightingFallback = null) => new()
    {
        MappingOnboardProfileId = power?.ButtonMappings is not null ? power.MappingOnboardProfileId :
            device?.ButtonMappings is not null ? device.MappingOnboardProfileId : global?.MappingOnboardProfileId,
        PollingRateHertz = First(power?.PollingRateHertz, device?.PollingRateHertz, global?.PollingRateHertz),
        FullscreenPollingRateHertz = First(
            power?.FullscreenPollingRateHertz,
            device?.FullscreenPollingRateHertz,
            global?.FullscreenPollingRateHertz),
        GamingModeEnabled = First(power?.GamingModeEnabled, device?.GamingModeEnabled, global?.GamingModeEnabled),
        GameModeDisableWindowsKey = First(
            power?.GameModeDisableWindowsKey,
            device?.GameModeDisableWindowsKey,
            global?.GameModeDisableWindowsKey),
        GameModeDisableAltTab = First(
            power?.GameModeDisableAltTab,
            device?.GameModeDisableAltTab,
            global?.GameModeDisableAltTab),
        GameModeDisableAltF4 = First(
            power?.GameModeDisableAltF4,
            device?.GameModeDisableAltF4,
            global?.GameModeDisableAltF4),
        SwitchType = power?.SwitchType ?? device?.SwitchType ?? global?.SwitchType,
        AnalogKeyEnabled = First(power?.AnalogKeyEnabled, device?.AnalogKeyEnabled, global?.AnalogKeyEnabled),
        GamepadRemapEnabled = First(
            power?.GamepadRemapEnabled,
            device?.GamepadRemapEnabled,
            global?.GamepadRemapEnabled),
        SnapTapEnabled = First(power?.SnapTapEnabled, device?.SnapTapEnabled, global?.SnapTapEnabled),
        ModTapEnabled = First(power?.ModTapEnabled, device?.ModTapEnabled, global?.ModTapEnabled),
        DebounceMilliseconds = First(
            power?.DebounceMilliseconds,
            device?.DebounceMilliseconds,
            global?.DebounceMilliseconds),
        OledBrightness = First(power?.OledBrightness, device?.OledBrightness, global?.OledBrightness),
        OledLanguage = power?.OledLanguage ?? device?.OledLanguage ?? global?.OledLanguage,
        KnobMode = First(power?.KnobMode, device?.KnobMode, global?.KnobMode),
        WristRestLightingEnabled = power?.WristRestLightingEnabled ??
            device?.WristRestLightingEnabled ??
            global?.WristRestLightingEnabled ??
            lightingFallback?.Keyboard.WristRestLightingEnabled,
        Oled = OledProfileSettings.Merge(global?.Oled, device?.Oled, power?.Oled),
        ButtonMappings = CloneMappings(power?.ButtonMappings ?? device?.ButtonMappings ?? global?.ButtonMappings),
        HostButtonMappings = CloneMappings(device?.HostButtonMappings),
        Keymaps = CloneKeymaps(power?.Keymaps ?? device?.Keymaps ?? global?.Keymaps),
        ActiveKeymapId = power?.ActiveKeymapId ?? device?.ActiveKeymapId ?? global?.ActiveKeymapId,
    };

    private static List<KeyboardKeymapProfile>? CloneKeymaps(
        IReadOnlyList<KeyboardKeymapProfile>? keymaps) =>
        keymaps?.Select(keymap => keymap.Clone()).ToList();
}
