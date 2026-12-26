using System.Text.Json;

namespace OpenSynapse.Core.Profiles;

public sealed partial class ProfileDefinition
{
    internal ProfileDefinition Clone()
    {
        ApplySafeDefaults();
        var clone = new ProfileDefinition
        {
            Global = CloneSettings(Global),
            PluggedIn = ClonePower(PluggedIn),
            LowPowerAdapter = ClonePower(LowPowerAdapter),
            OnBattery = ClonePower(OnBattery),
            Shortcuts = Shortcuts.Clone(),
            StudioLighting = StudioLighting,
            LightingColorPresets = LightingColorPresets.Select(preset => preset.Clone()).ToList(),
            Macros = Macros.Select(macro => macro.Clone()).ToList(),
            SystemMacros = SystemMacros.Select(macro => macro.Clone()).ToList(),
            ExcludedDeviceKeys = ExcludedDeviceKeys.ToList(),
        };
        foreach (var (key, settings) in Devices)
        {
            clone.Devices[key] = CloneDevice(settings);
        }

        return clone;
    }

    private static ProfileSettings CloneSettings(ProfileSettings source) => new()
    {
        Ripsaw = source.Ripsaw.Clone(),
        Blade = CloneBlade(source.Blade),
        Viper = CloneMouse(source.Viper),
        Keyboard = CloneKeyboard(source.Keyboard),
        Headset = CloneHeadset(source.Headset),
        CoolingPad = CloneCoolingPad(source.CoolingPad),
        Gamepad = CloneGamepad(source.Gamepad),
        Chroma = source.Chroma.Clone(),
        Haptics = source.Haptics.Clone(),
        Mixer = source.Mixer.Clone(),
        Raptor = source.Raptor.Clone(),
        Kiyo = source.Kiyo.Clone(),
        Thermal = source.Thermal.Clone(),
        MonitorStand = source.MonitorStand.Clone(),
        Display = CloneDisplay(source.Display),
        Lighting = CloneLighting(source.Lighting),
        LightingZones = CloneZones(source.LightingZones),
    };

    private static DeviceProfileSettings CloneDevice(DeviceProfileSettings source) => new()
    {
        Ripsaw = source.Ripsaw.Clone(),
        Blade = CloneBlade(source.Blade),
        Viper = CloneMouse(source.Viper),
        Keyboard = CloneKeyboard(source.Keyboard),
        Headset = CloneHeadset(source.Headset),
        CoolingPad = CloneCoolingPad(source.CoolingPad),
        Gamepad = CloneGamepad(source.Gamepad),
        Chroma = source.Chroma.Clone(),
        Haptics = source.Haptics.Clone(),
        Mixer = source.Mixer.Clone(),
        Raptor = source.Raptor.Clone(),
        Kiyo = source.Kiyo.Clone(),
        Thermal = source.Thermal.Clone(),
        MonitorStand = source.MonitorStand.Clone(),
        Display = CloneDisplay(source.Display),
        Lighting = CloneLighting(source.Lighting),
        LightingZones = CloneZones(source.LightingZones),
        LightingEnabled = source.LightingEnabled,
        ChromaOverrideEnabled = source.ChromaOverrideEnabled,
        Extras = source.Extras.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.OrdinalIgnoreCase),
        ExtensionData = source.ExtensionData is null
            ? null
            : new Dictionary<string, JsonElement>(source.ExtensionData, StringComparer.OrdinalIgnoreCase),
    };

    private static PowerProfileOverrides ClonePower(PowerProfileOverrides source) => new()
    {
        Ripsaw = source.Ripsaw.Clone(),
        Blade = CloneBlade(source.Blade),
        Viper = CloneMouse(source.Viper),
        Keyboard = CloneKeyboard(source.Keyboard),
        Headset = CloneHeadset(source.Headset),
        CoolingPad = CloneCoolingPad(source.CoolingPad),
        Gamepad = CloneGamepad(source.Gamepad),
        Chroma = source.Chroma.Clone(),
        Haptics = source.Haptics.Clone(),
        Mixer = source.Mixer.Clone(),
        Raptor = source.Raptor.Clone(),
        Kiyo = source.Kiyo.Clone(),
        Thermal = source.Thermal.Clone(),
        MonitorStand = source.MonitorStand.Clone(),
        Display = CloneDisplay(source.Display),
        Lighting = CloneLighting(source.Lighting),
        LightingZones = CloneZones(source.LightingZones),
        RazerHidLightingZones = source.RazerHidLightingZones.ToDictionary(
            pair => pair.Key,
            pair => CloneZones(pair.Value),
            StringComparer.OrdinalIgnoreCase),
        RazerHidLighting = source.RazerHidLighting.ToDictionary(
            pair => pair.Key,
            pair => CloneLighting(pair.Value),
            StringComparer.OrdinalIgnoreCase),
    };

    private static BladeProfileSettings CloneBlade(BladeProfileSettings source) => new()
    {
        KeyboardBrightness = source.KeyboardBrightness,
        PerformanceMode = source.PerformanceMode,
        FanControlMode = source.FanControlMode,
        FanMode = source.FanMode,
        FanTargetRpm = source.FanTargetRpm,
        FanCurve = source.FanCurve?.Clone(),
        ChargeLimitPercent = source.ChargeLimitPercent,
        RefreshRateHertz = source.RefreshRateHertz,
        MaxFanMode = source.MaxFanMode,
        CpuBoostMode = source.CpuBoostMode,
        GpuBoostMode = source.GpuBoostMode,
        LogoMode = source.LogoMode,
        GamingModeEnabled = source.GamingModeEnabled,
        SnapTapEnabled = source.SnapTapEnabled,
        MappingPreset = source.MappingPreset,
        LightingEnabled = source.LightingEnabled,
        ChromaOverrideEnabled = source.ChromaOverrideEnabled,
        LightingColorMemory = source.LightingColorMemory is null
            ? null
            : new Dictionary<string, string>(source.LightingColorMemory, StringComparer.OrdinalIgnoreCase),
        DisplayBrightnessPercent = source.DisplayBrightnessPercent,
        StartupAnimationEnabled = source.StartupAnimationEnabled,
        AutoSleepSeconds = source.AutoSleepSeconds,
        TimeToDimSeconds = source.TimeToDimSeconds,
        IndicatorLedEnabled = source.IndicatorLedEnabled,
        GpuCardDetectionEnabled = source.GpuCardDetectionEnabled,
        NativeDisplayModeEnabled = source.NativeDisplayModeEnabled,
        LocalDimmingEnabled = source.LocalDimmingEnabled,
        CpuPowerBoostMode = source.CpuPowerBoostMode,
        GpuCoreClockOffsetMhz = source.GpuCoreClockOffsetMhz,
        GpuMemoryClockOffsetMhz = source.GpuMemoryClockOffsetMhz,
        GpuCoreClockLimitMhz = source.GpuCoreClockLimitMhz,
        CpuCurveOffset = source.CpuCurveOffset,
        CpuPowerLimitWatts = source.CpuPowerLimitWatts,
        CpuPowerLimitPl1Watts = source.CpuPowerLimitPl1Watts,
        CpuPowerLimitPl2Watts = source.CpuPowerLimitPl2Watts,
        CpuPowerXtu = source.CpuPowerXtu,
        GpuMode = source.GpuMode,
    };

    private static MouseProfileSettings CloneMouse(MouseProfileSettings source) => new()
    {
        DpiX = source.DpiX,
        DpiY = source.DpiY,
        DynamicSensitivity = source.DynamicSensitivity?.Clone(),
        PollingRateHertz = source.PollingRateHertz,
        FullscreenPollingRateHertz = source.FullscreenPollingRateHertz,
        InGamePollingRateEnabled = source.InGamePollingRateEnabled,
        InGamePollingRateWiredHertz = source.InGamePollingRateWiredHertz,
        InGamePollingRateWirelessHertz = source.InGamePollingRateWirelessHertz,
        IdleSeconds = source.IdleSeconds,
        LowBatteryThresholdPercent = source.LowBatteryThresholdPercent,
        AutoSleepSeconds = source.AutoSleepSeconds,
        ChargeLimitPercent = source.ChargeLimitPercent,
        BatteryChemistry = source.BatteryChemistry,
        ScrollMode = source.ScrollMode,
        ScrollModeMask = source.ScrollModeMask,
        ScrollFreeNotched = source.ScrollFreeNotched,
        ScrollAccelerationEnabled = source.ScrollAccelerationEnabled,
        ScrollAccelerationLevel = source.ScrollAccelerationLevel,
        SmartReelEnabled = source.SmartReelEnabled,
        SmartReelThreshold = source.SmartReelThreshold,
        ActiveOnboardProfileId = source.ActiveOnboardProfileId,
        HapticScrollLevel = source.HapticScrollLevel,
        HapticScroll = source.HapticScroll?.Clone(),
        HapticBrowserMode = source.HapticBrowserMode?.Clone(),
        HapticProfileId = source.HapticProfileId,
        PowerPlan = source.PowerPlan,
        SmartIlluminationEnabled = source.SmartIlluminationEnabled,
        SmartDimming = source.SmartDimming?.Clone(),
        LightingPower = source.LightingPower?.Clone(),
        SleepTimeoutSeconds = source.SleepTimeoutSeconds,
        SnapTapEnabled = source.SnapTapEnabled,
        DebounceMilliseconds = source.DebounceMilliseconds,
        HapticMode = source.HapticMode,
        HapticAccelerationLevel = source.HapticAccelerationLevel,
        HapticMaskTime = source.HapticMaskTime,
        HapticLevel = source.HapticLevel,
        DpiStages = source.DpiStages?.Clone(),
        ButtonAssignments = source.ButtonAssignments?.Select(assignment => assignment.Clone()).ToList(),
        ButtonMappings = source.ButtonMappings?.Select(mapping => mapping.Clone()).ToList(),
    };

    private static KeyboardProfileSettings CloneKeyboard(KeyboardProfileSettings source) => new()
    {
        MappingOnboardProfileId = source.MappingOnboardProfileId,
        PollingRateHertz = source.PollingRateHertz,
        FullscreenPollingRateHertz = source.FullscreenPollingRateHertz,
        GamingModeEnabled = source.GamingModeEnabled,
        GameModeDisableWindowsKey = source.GameModeDisableWindowsKey,
        GameModeDisableAltTab = source.GameModeDisableAltTab,
        GameModeDisableAltF4 = source.GameModeDisableAltF4,
        SwitchType = source.SwitchType,
        AnalogKeyEnabled = source.AnalogKeyEnabled,
        GamepadRemapEnabled = source.GamepadRemapEnabled,
        SnapTapEnabled = source.SnapTapEnabled,
        ModTapEnabled = source.ModTapEnabled,
        DebounceMilliseconds = source.DebounceMilliseconds,
        OledBrightness = source.OledBrightness,
        OledLanguage = source.OledLanguage,
        KnobMode = source.KnobMode,
        WristRestLightingEnabled = source.WristRestLightingEnabled,
        Oled = source.Oled?.Clone(),
        ButtonMappings = source.ButtonMappings?.Select(mapping => mapping.Clone()).ToList(),
        HostButtonMappings = source.HostButtonMappings?.Select(mapping => mapping.Clone()).ToList(),
        Keymaps = source.Keymaps?.Select(keymap => keymap.Clone()).ToList(),
        ActiveKeymapId = source.ActiveKeymapId,
    };

    private static HeadsetProfileSettings CloneHeadset(HeadsetProfileSettings source) => new()
    {
        VolumePercent = source.VolumePercent,
        SpeakerMute = source.SpeakerMute,
        SideTone = source.SideTone,
        GameModeEnabled = source.GameModeEnabled,
        MultipointEnabled = source.MultipointEnabled,
        GameChatBalance = source.GameChatBalance,
        AncEnabled = source.AncEnabled,
        AncModeIndex = source.AncModeIndex,
        AncLevel = source.AncLevel,
        ThxEnabled = source.ThxEnabled,
        ThxSpatialEnabled = source.ThxSpatialEnabled,
        ThxEqualizerEnabled = source.ThxEqualizerEnabled,
        ThxPreset = source.ThxPreset,
        ThxBands = source.ThxBands is null ? null : new(source.ThxBands, StringComparer.OrdinalIgnoreCase),
        ThxBandsByPreset = CloneBandsByPreset(source.ThxBandsByPreset),
        ThxNormalizationEnabled = source.ThxNormalizationEnabled,
        ThxNormalizationLevel = source.ThxNormalizationLevel,
        ThxVoiceClarityEnabled = source.ThxVoiceClarityEnabled,
        ThxVoiceClarityLevel = source.ThxVoiceClarityLevel,
        ThxBassBoostEnabled = source.ThxBassBoostEnabled,
        ThxBassBoostLevel = source.ThxBassBoostLevel,
        ThxSidetoneEnabled = source.ThxSidetoneEnabled,
        ThxSidetoneLevel = source.ThxSidetoneLevel,
        ThxCaptureNormalizationEnabled = source.ThxCaptureNormalizationEnabled,
        ThxCaptureNormalizationLevel = source.ThxCaptureNormalizationLevel,
        ThxCaptureVocalClarityEnabled = source.ThxCaptureVocalClarityEnabled,
        ThxCaptureVocalClarityLevel = source.ThxCaptureVocalClarityLevel,
        ThxCaptureNoiseReductionEnabled = source.ThxCaptureNoiseReductionEnabled,
        ThxCaptureNoiseReductionLevel = source.ThxCaptureNoiseReductionLevel,
        ThxCaptureVoiceGateEnabled = source.ThxCaptureVoiceGateEnabled,
        ThxCaptureVoiceGateLevel = source.ThxCaptureVoiceGateLevel,
        EqPreset = source.EqPreset,
        BlackSharkEq = source.BlackSharkEq?.Clone(),
        BlackSharkMicEq = source.BlackSharkMicEq?.Clone(),
        HyperSpeedMode = source.HyperSpeedMode,
        AudioOutputSource = source.AudioOutputSource,
        TapSpeed = source.TapSpeed,
        EqBands = CloneIntMap(source.EqBands),
        EqBandsTenths = CloneIntMap(source.EqBandsTenths),
        EqBandsByPreset = CloneBandsByPreset(source.EqBandsByPreset),
        MicEqPreset = source.MicEqPreset,
        MicEqBands = CloneIntMap(source.MicEqBands),
        MicEqBandsTenths = CloneIntMap(source.MicEqBandsTenths),
        XboxControls = CloneIntMap(source.XboxControls),
        Bass = source.Bass,
        MicrophoneVolumePercent = source.MicrophoneVolumePercent,
        MicrophoneMute = source.MicrophoneMute,
        MicrophoneSampleRate = source.MicrophoneSampleRate,
        NoiseSuppression = source.NoiseSuppression,
        AudioSourceIndex = source.AudioSourceIndex,
        SpatialMode = source.SpatialMode,
        Dolby = source.Dolby,
        NightMode = source.NightMode,
        VoicePrompts = source.VoicePrompts,
        MicDeEsser = source.MicDeEsser,
        MicLimiterDb = source.MicLimiterDb,
        MicReverbIndex = source.MicReverbIndex,
        MicReverbIntensity = source.MicReverbIntensity,
        MicCompressorEnabled = source.MicCompressorEnabled,
        MicCompressorProfile = source.MicCompressorProfile,
        MicCompressorDb = source.MicCompressorDb,
        MicCompressorRatio = source.MicCompressorRatio,
        MicCompressorAttack = source.MicCompressorAttack,
        MicCompressorRelease = source.MicCompressorRelease,
        MicMonitoringEnabled = source.MicMonitoringEnabled,
        ParametricEqEnabled = source.ParametricEqEnabled,
        ParametricEqBandIndex = source.ParametricEqBandIndex,
        ParametricEqFrequency = source.ParametricEqFrequency,
        ParametricEqGain = source.ParametricEqGain,
        ParametricEqQ = source.ParametricEqQ,
        ParametricEqProfile = source.ParametricEqProfile,
        ParametricEqDirection = source.ParametricEqDirection,
        ParametricEqFilterType = source.ParametricEqFilterType,
        SeirenParametricEq = source.SeirenParametricEq?.Clone(),
        HapticsStrength = source.HapticsStrength,
        HapticsEnabled = source.HapticsEnabled,
        AutoPause = source.AutoPause,
        AutoShutdownMinutes = source.AutoShutdownMinutes,
        AutoSleepEnabled = source.AutoSleepEnabled,
        Dnd = source.Dnd,
        GestureControl = source.GestureControl,
        ChromaBrightness = source.ChromaBrightness,
        ChromaEffect = source.ChromaEffect,
        ChromaParameters = CloneStringMap(source.ChromaParameters),
        KrakenOled = source.KrakenOled?.Clone(),
    };

    private static CoolingPadProfileSettings CloneCoolingPad(CoolingPadProfileSettings source) => new()
    {
        FanMode = source.FanMode,
        FanTargetRpm = source.FanTargetRpm,
        FanLowRpm = source.FanLowRpm,
        FanMidRpm = source.FanMidRpm,
        FanHighRpm = source.FanHighRpm,
        FanCurve = source.FanCurve?.Clone(),
        LightingEnabled = source.LightingEnabled,
        LightingEffect = source.LightingEffect,
        LightingParameters = CloneStringMap(source.LightingParameters),
    };

    private static GamepadProfileSettings CloneGamepad(GamepadProfileSettings source) => new()
    {
        PollingRateHertz = source.PollingRateHertz,
        PollingRateWirelessHertz = source.PollingRateWirelessHertz,
        VibrationStrengthPercent = source.VibrationStrengthPercent,
        AudioHapticsEnabled = source.AudioHapticsEnabled,
        AudioHapticsIntensityPercent = source.AudioHapticsIntensityPercent,
        LeftStickDeadzone = source.LeftStickDeadzone,
        RightStickDeadzone = source.RightStickDeadzone,
        LeftStickSensitivity = source.LeftStickSensitivity,
        RightStickSensitivity = source.RightStickSensitivity,
        LeftStickCircularity = source.LeftStickCircularity,
        RightStickCircularity = source.RightStickCircularity,
        LeftStickPreventDoubleDeadzone = source.LeftStickPreventDoubleDeadzone,
        RightStickPreventDoubleDeadzone = source.RightStickPreventDoubleDeadzone,
        TriggerMode = source.TriggerMode,
        LeftTrigger = source.LeftTrigger?.Clone(),
        RightTrigger = source.RightTrigger?.Clone(),
        IgnoreDpadDiagonals = source.IgnoreDpadDiagonals,
        SocdModeIndex = source.SocdModeIndex,
        ButtonAssignments = source.ButtonAssignments?
            .Select(assignment => assignment.Clone())
            .ToList(),
        LightingEnabled = source.LightingEnabled,
        LightingEffect = source.LightingEffect,
        LightingParameters = CloneStringMap(source.LightingParameters),
        Calibration = source.Calibration?.Clone(),
    };

    private static DisplayProfileSettings CloneDisplay(DisplayProfileSettings source) => new()
    {
        BrightnessPercent = source.BrightnessPercent,
        RefreshRateHertz = source.RefreshRateHertz,
        LocalDimmingEnabled = source.LocalDimmingEnabled,
        NativeDisplayModeEnabled = source.NativeDisplayModeEnabled,
    };

    private static LightingProfile CloneLighting(LightingProfile source) => new()
    {
        Effect = source.Effect,
        Parameters = new Dictionary<string, string>(source.Parameters, StringComparer.OrdinalIgnoreCase),
    };

    private static Dictionary<string, LightingProfile> CloneZones(
        IReadOnlyDictionary<string, LightingProfile>? source) =>
        source is null
            ? new Dictionary<string, LightingProfile>(StringComparer.OrdinalIgnoreCase)
            : source.ToDictionary(
                pair => pair.Key,
                pair => CloneLighting(pair.Value),
                StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, int>? CloneIntMap(IReadOnlyDictionary<string, int>? source) =>
        source is null
            ? null
            : new Dictionary<string, int>(source, StringComparer.OrdinalIgnoreCase);

    internal static Dictionary<string, Dictionary<string, double>>? CloneBandsByPreset(
        IReadOnlyDictionary<string, Dictionary<string, double>>? source) =>
        source is null
            ? null
            : source.ToDictionary(
                pair => pair.Key,
                pair => new Dictionary<string, double>(pair.Value, StringComparer.OrdinalIgnoreCase),
                StringComparer.OrdinalIgnoreCase);

    private static Dictionary<string, string>? CloneStringMap(
        IReadOnlyDictionary<string, string>? source) =>
        source is null
            ? null
            : new Dictionary<string, string>(source, StringComparer.OrdinalIgnoreCase);
}
