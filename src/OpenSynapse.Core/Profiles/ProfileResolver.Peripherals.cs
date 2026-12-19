namespace OpenSynapse.Core.Profiles;

public static partial class ProfileResolver
{
    private static ChromaProfileSettings ResolveChroma(
        ChromaProfileSettings? global,
        ChromaProfileSettings? device,
        ChromaProfileSettings? power,
        ChromaProfileSettings? fallback = null) => new()
    {
        BrightnessPercent = power?.BrightnessPercent ??
            device?.BrightnessPercent ??
            global?.BrightnessPercent ??
            fallback?.BrightnessPercent,
        Effect = power?.Effect ?? device?.Effect ?? global?.Effect ?? fallback?.Effect,
        PrimaryColor = power?.PrimaryColor ?? device?.PrimaryColor ?? global?.PrimaryColor ?? fallback?.PrimaryColor,
        SecondaryColor = power?.SecondaryColor ?? device?.SecondaryColor ??
            global?.SecondaryColor ?? fallback?.SecondaryColor,
        ArgbFrames = CloneMap(
            power?.ArgbFrames ?? device?.ArgbFrames ?? global?.ArgbFrames ?? fallback?.ArgbFrames),
        WirelessArgb = ResolveWirelessArgb(
            power?.WirelessArgb, device?.WirelessArgb, global?.WirelessArgb, fallback?.WirelessArgb),
    };

    private static ChromaWirelessArgbProfileSettings? ResolveWirelessArgb(params ChromaWirelessArgbProfileSettings?[] scopes)
    {
        bool? customFrameActive = null;
        bool? isStripMode = null;
        ChromaWirelessArgbLayoutProfile? strip = null;
        ChromaWirelessArgbLayoutProfile? fan = null;
        foreach (var scope in scopes)
        {
            if (scope is null) continue;
            customFrameActive ??= scope.CustomFrameActive;
            isStripMode ??= scope.IsStripMode;
            strip ??= scope.Strip;
            fan ??= scope.Fan;
        }

        if (customFrameActive is null && isStripMode is null && strip is null && fan is null)
        {
            return null;
        }

        return new ChromaWirelessArgbProfileSettings
        {
            CustomFrameActive = customFrameActive,
            IsStripMode = isStripMode,
            Strip = strip?.Clone(),
            Fan = fan?.Clone(),
        };
    }

    private static HapticsProfileSettings ResolveHaptics(
        HapticsProfileSettings? global,
        HapticsProfileSettings? device,
        HapticsProfileSettings? power)
    {
        var regions = new Dictionary<string, HapticsRegionProfileSettings>(StringComparer.Ordinal);
        foreach (var regionId in HapticsProfileSettings.RegionIds)
        {
            HapticsRegionProfileSettings? globalRegion = null;
            HapticsRegionProfileSettings? deviceRegion = null;
            HapticsRegionProfileSettings? powerRegion = null;
            global?.Regions?.TryGetValue(regionId, out globalRegion);
            device?.Regions?.TryGetValue(regionId, out deviceRegion);
            power?.Regions?.TryGetValue(regionId, out powerRegion);
            var enabled = First(powerRegion?.Enabled, deviceRegion?.Enabled, globalRegion?.Enabled);
            var percentage = First(
                powerRegion?.Percentage, deviceRegion?.Percentage, globalRegion?.Percentage);
            if (enabled is not null || percentage is not null)
            {
                regions[regionId] = new HapticsRegionProfileSettings
                {
                    Enabled = enabled,
                    Percentage = percentage,
                };
            }
        }

        return new HapticsProfileSettings
        {
            Enabled = First(power?.Enabled, device?.Enabled, global?.Enabled),
            Intensity = First(power?.Intensity, device?.Intensity, global?.Intensity),
            Gain = First(power?.Gain, device?.Gain, global?.Gain),
            Perception = First(power?.Perception, device?.Perception, global?.Perception),
            Transient = First(power?.Transient, device?.Transient, global?.Transient),
            SignalGain = First(power?.SignalGain, device?.SignalGain, global?.SignalGain),
            ApplyToAllRegions = First(
                power?.ApplyToAllRegions,
                device?.ApplyToAllRegions,
                global?.ApplyToAllRegions),
            Regions = regions.Count == 0 ? null : regions,
        };
    }

    private static MixerProfileSettings ResolveMixer(
        MixerProfileSettings? global,
        MixerProfileSettings? device,
        MixerProfileSettings? power) => new()
    {
        ChannelMutes = (power?.ChannelMutes ?? device?.ChannelMutes ?? global?.ChannelMutes)?.ToList(),
        MicMute = First(power?.MicMute, device?.MicMute, global?.MicMute),
        BrightnessPercent = First(
            power?.BrightnessPercent,
            device?.BrightnessPercent,
            global?.BrightnessPercent),
        Routing = (power?.Routing ?? device?.Routing ?? global?.Routing)?.ToList(),
        MicEqEnabled = First(power?.MicEqEnabled, device?.MicEqEnabled, global?.MicEqEnabled),
        MicEqBands = (power?.MicEqBands ?? device?.MicEqBands ?? global?.MicEqBands)?.ToList(),
    };

    private static RaptorProfileSettings ResolveRaptor(
        RaptorProfileSettings? global,
        RaptorProfileSettings? device,
        RaptorProfileSettings? power) => new()
    {
        DisplayMode = First(power?.DisplayMode, device?.DisplayMode, global?.DisplayMode),
        Brightness = First(power?.Brightness, device?.Brightness, global?.Brightness),
        Contrast = First(power?.Contrast, device?.Contrast, global?.Contrast),
        Overdrive = First(power?.Overdrive, device?.Overdrive, global?.Overdrive),
        Gamma = First(power?.Gamma, device?.Gamma, global?.Gamma),
        ColorPreset = First(power?.ColorPreset, device?.ColorPreset, global?.ColorPreset),
        RedPercent = First(power?.RedPercent, device?.RedPercent, global?.RedPercent),
        GreenPercent = First(power?.GreenPercent, device?.GreenPercent, global?.GreenPercent),
        BluePercent = First(power?.BluePercent, device?.BluePercent, global?.BluePercent),
        Gamut = First(power?.Gamut, device?.Gamut, global?.Gamut),
        ThxCinemaEnabled = First(
            power?.ThxCinemaEnabled,
            device?.ThxCinemaEnabled,
            global?.ThxCinemaEnabled),
    };

    private static KiyoProfileSettings ResolveKiyo(
        KiyoProfileSettings? global,
        KiyoProfileSettings? device,
        KiyoProfileSettings? power) => new()
    {
        Brightness = First(
            power?.Brightness,
            device?.Brightness,
            global?.Brightness),
        Contrast = First(
            power?.Contrast,
            device?.Contrast,
            global?.Contrast),
        Saturation = First(
            power?.Saturation,
            device?.Saturation,
            global?.Saturation),
        WhiteBalanceAuto = First(
            power?.WhiteBalanceAuto,
            device?.WhiteBalanceAuto,
            global?.WhiteBalanceAuto),
        WhiteBalanceTemperature = First(
            power?.WhiteBalanceTemperature,
            device?.WhiteBalanceTemperature,
            global?.WhiteBalanceTemperature),
        FocusAuto = First(
            power?.FocusAuto,
            device?.FocusAuto,
            global?.FocusAuto),
        FocusValue = First(
            power?.FocusValue,
            device?.FocusValue,
            global?.FocusValue),
    };

    private static ThermalProfileSettings ResolveThermal(
        ThermalProfileSettings? global,
        ThermalProfileSettings? device,
        ThermalProfileSettings? power)
    {
        // A fan curve is one coherent unit: do not combine a mode from one layer
        // with an unrelated port table from another.
        var source = RazerPwmThermalDefaults.IsExplicitlyConfigured(power)
            ? power
            : RazerPwmThermalDefaults.IsExplicitlyConfigured(device)
                ? device
                : global ?? new ThermalProfileSettings();
        return RazerPwmThermalDefaults.Normalize(source);
    }

    private static MonitorStandProfileSettings ResolveMonitorStand(
        MonitorStandProfileSettings? global,
        MonitorStandProfileSettings? device,
        MonitorStandProfileSettings? power)
    {
        var source = RazerMonitorStandDefaults.IsExplicitlyConfigured(power)
            ? power
            : RazerMonitorStandDefaults.IsExplicitlyConfigured(device)
                ? device
                : global ?? new MonitorStandProfileSettings();
        return RazerMonitorStandDefaults.Normalize(source);
    }

    private static GamepadProfileSettings ResolveGamepad(
        GamepadProfileSettings? global,
        GamepadProfileSettings? device,
        GamepadProfileSettings? power,
        PowerProfileOverrides? lightingFallback = null) => new()
    {
        PollingRateHertz = First(power?.PollingRateHertz, device?.PollingRateHertz, global?.PollingRateHertz),
        PollingRateWirelessHertz = power?.PollingRateWirelessHertz ??
            power?.PollingRateHertz ??
            device?.PollingRateWirelessHertz ??
            device?.PollingRateHertz ??
            global?.PollingRateWirelessHertz ??
            global?.PollingRateHertz,
        VibrationStrengthPercent = First(
            power?.VibrationStrengthPercent,
            device?.VibrationStrengthPercent,
            global?.VibrationStrengthPercent),
        AudioHapticsEnabled = First(
            power?.AudioHapticsEnabled,
            device?.AudioHapticsEnabled,
            global?.AudioHapticsEnabled),
        AudioHapticsIntensityPercent = First(
            power?.AudioHapticsIntensityPercent,
            device?.AudioHapticsIntensityPercent,
            global?.AudioHapticsIntensityPercent),
        LeftStickDeadzone = First(power?.LeftStickDeadzone, device?.LeftStickDeadzone, global?.LeftStickDeadzone),
        RightStickDeadzone = First(
            power?.RightStickDeadzone,
            device?.RightStickDeadzone,
            global?.RightStickDeadzone),
        LeftStickSensitivity = First(
            power?.LeftStickSensitivity,
            device?.LeftStickSensitivity,
            global?.LeftStickSensitivity),
        RightStickSensitivity = First(
            power?.RightStickSensitivity,
            device?.RightStickSensitivity,
            global?.RightStickSensitivity),
        LeftStickCircularity =
            power?.LeftStickCircularity ?? device?.LeftStickCircularity ?? global?.LeftStickCircularity,
        RightStickCircularity =
            power?.RightStickCircularity ?? device?.RightStickCircularity ?? global?.RightStickCircularity,
        LeftStickPreventDoubleDeadzone = First(
            power?.LeftStickPreventDoubleDeadzone,
            device?.LeftStickPreventDoubleDeadzone,
            global?.LeftStickPreventDoubleDeadzone),
        RightStickPreventDoubleDeadzone = First(
            power?.RightStickPreventDoubleDeadzone,
            device?.RightStickPreventDoubleDeadzone,
            global?.RightStickPreventDoubleDeadzone),
        TriggerMode = power?.TriggerMode ?? device?.TriggerMode ?? global?.TriggerMode,
        LeftTrigger = (power?.LeftTrigger ?? device?.LeftTrigger ?? global?.LeftTrigger)?.Clone(),
        RightTrigger = (power?.RightTrigger ?? device?.RightTrigger ?? global?.RightTrigger)?.Clone(),
        IgnoreDpadDiagonals = First(
            power?.IgnoreDpadDiagonals,
            device?.IgnoreDpadDiagonals,
            global?.IgnoreDpadDiagonals),
        SocdModeIndex = First(power?.SocdModeIndex, device?.SocdModeIndex, global?.SocdModeIndex),
        ButtonAssignments = (power?.ButtonAssignments ??
                device?.ButtonAssignments ??
                global?.ButtonAssignments)
            ?.Select(assignment => assignment.Clone())
            .ToList(),
        LightingEnabled = power?.LightingEnabled ??
            device?.LightingEnabled ??
            global?.LightingEnabled ??
            lightingFallback?.Gamepad.LightingEnabled,
        LightingEffect = power?.LightingEffect ??
            device?.LightingEffect ??
            global?.LightingEffect ??
            lightingFallback?.Gamepad.LightingEffect,
        LightingParameters = CloneMap(
            power?.LightingParameters ??
            device?.LightingParameters ??
            global?.LightingParameters ??
            lightingFallback?.Gamepad.LightingParameters),
        Calibration = (power?.Calibration ??
            device?.Calibration ??
            global?.Calibration)?.Clone(),
    };
}
