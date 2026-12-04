using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.Profiles;

/// <summary>
/// Mouse settings shared by the Viper transport and the generic RazerHid mice.
/// The serialized property name stays "viper" so profiles written before the
/// generalisation keep loading.
/// </summary>
public sealed class MouseProfileSettings
{
    private static readonly byte[] Product184ButtonIds = [1, 2, 3, 4, 5, 9, 10, 96];

    public int? DpiX { get; set; }
    public int? DpiY { get; set; }
    public MouseDynamicSensitivityProfile? DynamicSensitivity { get; set; }
    public int? PollingRateHertz { get; set; }
    public int? FullscreenPollingRateHertz { get; set; }
    public int? IdleSeconds { get; set; }
    public int? LowBatteryThresholdPercent { get; set; }
    public int? AutoSleepSeconds { get; set; }
    public int? ChargeLimitPercent { get; set; }
    public byte? BatteryChemistry { get; set; }
    public string? ScrollMode { get; set; }
    public bool? ScrollFreeNotched { get; set; }
    public bool? ScrollAccelerationEnabled { get; set; }
    public int? ScrollAccelerationLevel { get; set; }
    public bool? SmartReelEnabled { get; set; }
    public int? SmartReelThreshold { get; set; }
    public int? ActiveOnboardProfileId { get; set; }
    public int? HapticScrollLevel { get; set; }
    public HapticScrollProfile? HapticScroll { get; set; }
    public int? HapticProfileId { get; set; }
    public string? PowerPlan { get; set; }
    public bool? SmartIlluminationEnabled { get; set; }
    public int? SleepTimeoutSeconds { get; set; }
    public bool? SnapTapEnabled { get; set; }
    public int? DebounceMilliseconds { get; set; }
    public int? HapticMode { get; set; }
    public int? HapticAccelerationLevel { get; set; }
    public int? HapticMaskTime { get; set; }
    public int? HapticLevel { get; set; }
    public ViperDpiStagesProfile? DpiStages { get; set; }
    public List<ViperButtonAssignmentProfile>? ButtonAssignments { get; set; }
    public List<ButtonMappingProfile>? ButtonMappings { get; set; }

    internal void ApplySafeDefaults()
    {
        DynamicSensitivity?.Validate();
        if (FullscreenPollingRateHertz is <= 0)
        {
            throw new InvalidDataException("Mouse fullscreen polling rate must be positive.");
        }
        ValidatePercent(LowBatteryThresholdPercent, nameof(LowBatteryThresholdPercent));
        ValidatePercent(ChargeLimitPercent, nameof(ChargeLimitPercent));
        if (AutoSleepSeconds is < 0)
        {
            throw new InvalidDataException("Mouse auto-sleep seconds cannot be negative.");
        }
        if (BatteryChemistry is byte chemistry && chemistry > 2)
        {
            throw new InvalidDataException("Viper battery chemistry must be 0, 1, or 2.");
        }
        if (!string.IsNullOrWhiteSpace(ScrollMode))
        {
            if (!Enum.TryParse<MouseScrollMode>(ScrollMode, ignoreCase: true, out var scrollMode) ||
                !Enum.IsDefined(scrollMode))
            {
                throw new InvalidDataException("Mouse scroll mode is not recognized.");
            }

            ScrollMode = scrollMode.ToString();
        }
        ValidateByte(ScrollAccelerationLevel, nameof(ScrollAccelerationLevel));
        ValidateByte(SmartReelThreshold, nameof(SmartReelThreshold));
        ValidateByte(ActiveOnboardProfileId, nameof(ActiveOnboardProfileId));
        if (HapticScrollLevel is < 1 or > 6)
        {
            throw new InvalidDataException("Haptic scroll level must be between 1 and 6.");
        }
        HapticScroll?.Validate();
        if (HapticProfileId is < 1 or > 5)
            throw new InvalidDataException("Hapticore profile must be between 1 and 5.");
        if (!string.IsNullOrWhiteSpace(PowerPlan))
        {
            if (!Enum.TryParse<MousePowerPlan>(PowerPlan, ignoreCase: true, out var powerPlan) ||
                !Enum.IsDefined(powerPlan))
            {
                throw new InvalidDataException("Mouse power plan is not recognized.");
            }

            PowerPlan = powerPlan.ToString();
        }
        if (SleepTimeoutSeconds is < 0)
        {
            throw new InvalidDataException("Mouse sleep timeout cannot be negative.");
        }
        if (DebounceMilliseconds is < 0 or > byte.MaxValue)
        {
            throw new InvalidDataException("Mouse debounce must be between 0 and 255 ms.");
        }
        if (HapticMode is < 0 or > 2)
        {
            throw new InvalidDataException("Mouse haptic mode must be between 0 and 2.");
        }
        ValidateByte(HapticAccelerationLevel, nameof(HapticAccelerationLevel));
        ValidateByte(HapticMaskTime, nameof(HapticMaskTime));
        if (HapticLevel is < 1 or > 6)
        {
            throw new InvalidDataException("Mouse haptic level must be between 1 and 6.");
        }
        DpiStages?.ApplySafeDefaults();
        ValidateButtonMappings(ButtonMappings);
        if (ButtonAssignments is null)
        {
            return;
        }
        if (ButtonAssignments.Count != 16 || ButtonAssignments.Any(assignment => assignment is null))
        {
            throw new InvalidDataException("Viper button assignments must contain exactly 16 valid assignments.");
        }

        foreach (var assignment in ButtonAssignments)
        {
            assignment.ApplySafeDefaults();
        }
        var targets = ButtonAssignments
            .Select(assignment => (assignment.ProfileId, assignment.ButtonId, assignment.Layer))
            .ToHashSet();
        if (targets.Count != ButtonAssignments.Count ||
            Product184ButtonIds.Any(buttonId =>
                !targets.Contains((1, buttonId, ViperButtonMappingLayer.Normal)) ||
                !targets.Contains((1, buttonId, ViperButtonMappingLayer.HyperShift))))
        {
            throw new InvalidDataException(
                "Viper button assignments must contain each Product 184 button and layer exactly once.");
        }
    }

    internal static void ValidatePercent(int? value, string name)
    {
        if (value is < 0 or > 100)
        {
            throw new InvalidDataException($"{name} must be between 0 and 100.");
        }
    }

    internal static void ValidateRange(int? value, int minimum, int maximum, string name)
    {
        if (value < minimum || value > maximum)
        {
            throw new InvalidDataException($"{name} must be between {minimum} and {maximum}.");
        }
    }

    internal static void ValidateNonNegative(int? value, string name)
    {
        if (value is < 0)
        {
            throw new InvalidDataException($"{name} cannot be negative.");
        }
    }

    internal static void ValidateButtonMappings(List<ButtonMappingProfile>? mappings)
    {
        if (mappings is null)
        {
            return;
        }
        if (mappings.Any(mapping => mapping is null))
        {
            throw new InvalidDataException("Button mappings cannot contain null entries.");
        }

        foreach (var mapping in mappings)
        {
            mapping.ApplySafeDefaults();
        }

        // A TKL or full-size keyboard can legitimately carry more than 64 keys.
        // The real bound is one entry per mode/button pair; keep the newest entry
        // so a repeated apply repairs an older duplicated profile instead of failing.
        var seen = new HashSet<(byte Mode, byte ButtonId)>();
        for (var index = mappings.Count - 1; index >= 0; index--)
        {
            var mapping = mappings[index];
            if (!seen.Add(((byte)(mapping.Mode ?? 0), mapping.ButtonId)))
            {
                mappings.RemoveAt(index);
            }
        }
    }

    private static void ValidateByte(int? value, string name)
    {
        if (value is < 0 or > byte.MaxValue)
        {
            throw new InvalidDataException($"{name} must be between 0 and 255.");
        }
    }
}

public sealed class KeyboardProfileSettings
{
    public int? MappingOnboardProfileId { get; set; }
    public int? PollingRateHertz { get; set; }
    public int? FullscreenPollingRateHertz { get; set; }
    public bool? GamingModeEnabled { get; set; }
    public string? SwitchType { get; set; }
    public bool? AnalogKeyEnabled { get; set; }
    public bool? GamepadRemapEnabled { get; set; }
    public bool? SnapTapEnabled { get; set; }
    public int? DebounceMilliseconds { get; set; }
    public int? OledBrightness { get; set; }
    public string? OledLanguage { get; set; }
    public int? KnobMode { get; set; }
    public bool? WristRestLightingEnabled { get; set; }
    public List<ButtonMappingProfile>? ButtonMappings { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidateRange(MappingOnboardProfileId, 1, byte.MaxValue, nameof(MappingOnboardProfileId));
        if (PollingRateHertz is <= 0)
        {
            throw new InvalidDataException("Keyboard polling rate must be positive.");
        }
        if (FullscreenPollingRateHertz is <= 0)
        {
            throw new InvalidDataException("Keyboard fullscreen polling rate must be positive.");
        }
        if (DebounceMilliseconds is < 0 or > byte.MaxValue)
        {
            throw new InvalidDataException("Keyboard debounce must be between 0 and 255 ms.");
        }
        MouseProfileSettings.ValidatePercent(OledBrightness, nameof(OledBrightness));
        if (!string.IsNullOrWhiteSpace(OledLanguage))
        {
            if (!Enum.TryParse<KeyboardOledLanguage>(OledLanguage, ignoreCase: true, out var language) ||
                !Enum.IsDefined(language))
            {
                throw new InvalidDataException("Keyboard OLED language is not recognized.");
            }

            OledLanguage = language.ToString();
        }
        if (KnobMode is < 0 or > 8)
        {
            throw new InvalidDataException("Keyboard knob mode must be between 0 and 8.");
        }
        MouseProfileSettings.ValidateButtonMappings(ButtonMappings);
    }
}

public enum MouseScrollMode
{
    Tactile,
    FreeSpin,
    MicroTactile,
}

public enum MousePowerPlan
{
    PowerSave,
    Balance,
    HighPerformance,
}

public enum KeyboardOledLanguage
{
    English = 0,
    Chinese = 1,
    Japanese = 2,
    German = 3,
    Korean = 4,
    French = 5,
}

public sealed class CoolingPadProfileSettings
{
    public string? FanMode { get; set; }
    public int? FanTargetRpm { get; set; }
    public BladeFanCurveProfile? FanCurve { get; set; }
    public bool? LightingEnabled { get; set; }
    public string? LightingEffect { get; set; }
    public Dictionary<string, string>? LightingParameters { get; set; }
    internal void ApplySafeDefaults()
    {
        if (FanTargetRpm is < 0 or > 2600 || (FanTargetRpm is > 0 and < 150) ||
            (FanTargetRpm is > 0 && FanTargetRpm % 50 != 0))
        {
            throw new InvalidDataException("Cooling pad fan target must be 0 or 150-2600 RPM in 50 RPM steps.");
        }
        FanCurve?.ApplySafeDefaults();
        LightingParameters = LightingParameters is null
            ? null
            : ProfileDictionary.Normalize(LightingParameters);
    }
}

public sealed class DisplayProfileSettings
{
    public int? BrightnessPercent { get; set; }
    public int? RefreshRateHertz { get; set; }
    public bool? LocalDimmingEnabled { get; set; }
    public bool? NativeDisplayModeEnabled { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidatePercent(BrightnessPercent, nameof(BrightnessPercent));
        if (RefreshRateHertz is <= 0)
        {
            throw new InvalidDataException("Display refresh rate must be positive.");
        }
    }
}

public sealed class DeviceSettingValue
{
    public string? Kind { get; set; }
    public string? Value { get; set; }

    internal void ApplySafeDefaults()
    {
        Kind = string.IsNullOrWhiteSpace(Kind) ? null : Kind;
    }

    internal DeviceSettingValue Clone() => new() { Kind = Kind, Value = Value };
}
