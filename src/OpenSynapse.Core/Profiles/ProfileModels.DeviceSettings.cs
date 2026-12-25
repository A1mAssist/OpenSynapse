using System.Text.Json.Serialization;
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
    public bool? InGamePollingRateEnabled { get; set; }
    public int? InGamePollingRateWiredHertz { get; set; }
    public int? InGamePollingRateWirelessHertz { get; set; }
    public int? IdleSeconds { get; set; }
    public int? LowBatteryThresholdPercent { get; set; }
    public int? AutoSleepSeconds { get; set; }
    public int? ChargeLimitPercent { get; set; }
    public byte? BatteryChemistry { get; set; }
    public string? ScrollMode { get; set; }
    public byte? ScrollModeMask { get; set; }
    public bool? ScrollFreeNotched { get; set; }
    public bool? ScrollAccelerationEnabled { get; set; }
    public int? ScrollAccelerationLevel { get; set; }
    public bool? SmartReelEnabled { get; set; }
    public int? SmartReelThreshold { get; set; }
    public int? ActiveOnboardProfileId { get; set; }
    public int? HapticScrollLevel { get; set; }
    public HapticScrollProfile? HapticScroll { get; set; }
    public MouseHapticBrowserModeProfile? HapticBrowserMode { get; set; }
    public int? HapticProfileId { get; set; }
    public string? PowerPlan { get; set; }
    public bool? SmartIlluminationEnabled { get; set; }
    public MouseSmartDimmingProfile? SmartDimming { get; set; }
    public MouseLightingPowerProfile? LightingPower { get; set; }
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
        if (InGamePollingRateWiredHertz is <= 0)
        {
            throw new InvalidDataException("Mouse in-game wired polling rate must be positive.");
        }
        if (InGamePollingRateWirelessHertz is <= 0)
        {
            throw new InvalidDataException("Mouse in-game wireless polling rate must be positive.");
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
        if (ScrollModeMask is < 1 or > 7)
            throw new InvalidDataException("At least one of the three scroll modes must remain enabled.");
        ValidateByte(SmartReelThreshold, nameof(SmartReelThreshold));
        ValidateByte(ActiveOnboardProfileId, nameof(ActiveOnboardProfileId));
        if (HapticScrollLevel is < 1 or > 6)
        {
            throw new InvalidDataException("Haptic scroll level must be between 1 and 6.");
        }
        HapticScroll?.Validate();
        HapticBrowserMode?.Validate();
        SmartDimming?.Validate();
        LightingPower?.Validate();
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
    public bool? GameModeDisableWindowsKey { get; set; }
    public bool? GameModeDisableAltTab { get; set; }
    public bool? GameModeDisableAltF4 { get; set; }
    public string? SwitchType { get; set; }
    public bool? AnalogKeyEnabled { get; set; }
    public bool? GamepadRemapEnabled { get; set; }
    public bool? SnapTapEnabled { get; set; }
    public bool? ModTapEnabled { get; set; }
    public int? DebounceMilliseconds { get; set; }
    public int? OledBrightness { get; set; }
    public string? OledLanguage { get; set; }
    public int? KnobMode { get; set; }
    public bool? WristRestLightingEnabled { get; set; }
    public OledProfileSettings? Oled { get; set; }
    public List<ButtonMappingProfile>? ButtonMappings { get; set; }
    public List<KeyboardKeymapProfile>? Keymaps { get; set; }
    public string? ActiveKeymapId { get; set; }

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
        Oled?.ApplySafeDefaults();
        if (Oled is { DialActiveMode: not null } or { DialModeStates: not null })
        {
            throw new InvalidDataException(
                "Keyboard OLED profiles cannot carry Kraken command-dial fields.");
        }
        MouseProfileSettings.ValidateButtonMappings(ButtonMappings);
        if (Keymaps is { Count: > 0 })
        {
            if (Keymaps.Count > 32)
            {
                throw new InvalidDataException("A keyboard profile carries at most 32 keymaps.");
            }

            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var keymap in Keymaps)
            {
                ArgumentNullException.ThrowIfNull(keymap);
                keymap.Id = keymap.Id?.Trim() ?? string.Empty;
                if (keymap.Id.Length == 0 || keymap.Id.Length > 64)
                {
                    throw new InvalidDataException("Each keyboard keymap needs a non-empty id of at most 64 characters.");
                }
                if (!ids.Add(keymap.Id))
                {
                    throw new InvalidDataException("Keyboard keymap ids must be unique within a profile.");
                }
                keymap.Name = string.IsNullOrWhiteSpace(keymap.Name) ? null : keymap.Name.Trim();
                if (keymap.Name is { Length: > 64 })
                {
                    throw new InvalidDataException("Keyboard keymap names carry at most 64 characters.");
                }
                MouseProfileSettings.ValidateButtonMappings(keymap.ButtonMappings);
            }
            if (string.IsNullOrWhiteSpace(ActiveKeymapId))
            {
                ActiveKeymapId = Keymaps[0].Id;
            }
            else
            {
                ActiveKeymapId = ActiveKeymapId.Trim();
                if (!ids.Contains(ActiveKeymapId))
                {
                    throw new InvalidDataException("The active keyboard keymap is not in the profile's keymap list.");
                }
            }
        }
        else
        {
            // Legacy profiles store one table in ButtonMappings and have no keymap id.
            ActiveKeymapId = null;
        }
    }
}

/// <summary>One host keymap for an analog keypad, with its own normal/HyperShift tables.</summary>
public sealed class KeyboardKeymapProfile
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public List<ButtonMappingProfile>? ButtonMappings { get; set; }

    public KeyboardKeymapProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        ButtonMappings = ButtonMappings?.Select(mapping => mapping.Clone()).ToList(),
    };
}

public sealed class OledProfileSettings
{
    public int? Brightness { get; set; }
    public int? Language { get; set; }
    public int? TimeToHome { get; set; }
    public int? TimeToDim { get; set; }
    public bool? ScreensaverEnabled { get; set; }
    public int? ScreensaverItem { get; set; }
    public int? HomeScreenActiveItem { get; set; }
    public bool? LowBatteryEnabled { get; set; }
    public int? LowBatteryThreshold { get; set; }
    public int? HomeScreenType { get; set; }
    public int? HomeScreenSlot { get; set; }
    public int? BannerImageState { get; set; }
    public int? BannerPosition { get; set; }
    public int? BannerScrollDirection { get; set; }
    public int? BannerImageIndex { get; set; }
    public int? VisualizerState { get; set; }
    public int? VisualizerType { get; set; }
    public int? MediaInformationState { get; set; }
    public int? AudioPosition { get; set; }
    public byte[]? AnimationStates { get; set; }
    public byte[]? ImageStates { get; set; }
    public int? DialActiveMode { get; set; }
    public byte[]? DialModeStates { get; set; }
    public int[]? SystemInfoItemTypes { get; set; }
    public int[]? SystemInfoItemPositions { get; set; }
    public int? SystemInfoSlideSwitchInterval { get; set; }
    public int? SystemInfoTemperatureFormat { get; set; }
    public int? SystemInfoTimeFormat { get; set; }
    public int? SystemInfoNotificationFlags { get; set; }

    /// <summary>
    /// Last complete class 0x17 home-screen payload read from hardware. This is a
    /// rollback-only snapshot and is never serialized or used to overwrite a saved
    /// profile with transient hardware state.
    /// </summary>
    [JsonIgnore]
    public byte[]? HardwareHomeScreenParameter { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidateRange(Brightness, 0, 100, nameof(Brightness));
        MouseProfileSettings.ValidateRange(Language, 0, 5, nameof(Language));
        MouseProfileSettings.ValidateRange(TimeToHome, 0, 4, nameof(TimeToHome));
        MouseProfileSettings.ValidateRange(TimeToDim, 0, 4, nameof(TimeToDim));
        MouseProfileSettings.ValidateRange(ScreensaverItem, 0, 255, nameof(ScreensaverItem));
        MouseProfileSettings.ValidateRange(HomeScreenActiveItem, 0, 7, nameof(HomeScreenActiveItem));
        MouseProfileSettings.ValidateRange(LowBatteryThreshold, 1, 100, nameof(LowBatteryThreshold));
        MouseProfileSettings.ValidateRange(HomeScreenType, 0, 7, nameof(HomeScreenType));
        MouseProfileSettings.ValidateRange(HomeScreenSlot, 0, 9, nameof(HomeScreenSlot));
        MouseProfileSettings.ValidateRange(BannerImageState, 0, 1, nameof(BannerImageState));
        MouseProfileSettings.ValidateRange(BannerPosition, 0, 1, nameof(BannerPosition));
        MouseProfileSettings.ValidateRange(
            BannerScrollDirection, 0, 3, nameof(BannerScrollDirection));
        MouseProfileSettings.ValidateRange(BannerImageIndex, 0, 7, nameof(BannerImageIndex));
        MouseProfileSettings.ValidateRange(VisualizerState, 0, 1, nameof(VisualizerState));
        MouseProfileSettings.ValidateRange(VisualizerType, 0, 2, nameof(VisualizerType));
        MouseProfileSettings.ValidateRange(
            MediaInformationState, 0, 1, nameof(MediaInformationState));
        MouseProfileSettings.ValidateRange(AudioPosition, 0, 1, nameof(AudioPosition));
        ValidateFlags(AnimationStates, 6, nameof(AnimationStates));
        ValidateFlags(ImageStates, 10, nameof(ImageStates));
        ValidateFlags(DialModeStates, 9, nameof(DialModeStates));
        if (DialActiveMode is { } mode && mode != 0 && mode is not (>= 16 and <= 23))
            throw new InvalidDataException("OLED dial active mode is not a documented Billie mode.");
        if (SystemInfoItemTypes is { } items)
        {
            if (items.Length != 6 || items.Any(value => value is < 0 or > 9))
            {
                throw new InvalidDataException(
                    "OLED system information requires six item types from 0 through 9.");
            }
        }
        if (SystemInfoItemPositions is { } positions)
        {
            if (positions.Length != 12 || positions.Any(value => value is < 0 or > 255))
            {
                throw new InvalidDataException(
                    "OLED system information requires twelve byte positions.");
            }
        }
        MouseProfileSettings.ValidateRange(
            SystemInfoSlideSwitchInterval, 0, 255, nameof(SystemInfoSlideSwitchInterval));
        MouseProfileSettings.ValidateRange(
            SystemInfoTemperatureFormat, 0, 1, nameof(SystemInfoTemperatureFormat));
        MouseProfileSettings.ValidateRange(
            SystemInfoTimeFormat, 0, 2, nameof(SystemInfoTimeFormat));
        MouseProfileSettings.ValidateRange(
            SystemInfoNotificationFlags, 0, 15, nameof(SystemInfoNotificationFlags));
    }

    public OledProfileSettings Clone() => new()
    {
        Brightness = Brightness, Language = Language, TimeToHome = TimeToHome,
        TimeToDim = TimeToDim, ScreensaverEnabled = ScreensaverEnabled,
        ScreensaverItem = ScreensaverItem, HomeScreenActiveItem = HomeScreenActiveItem,
        LowBatteryEnabled = LowBatteryEnabled, LowBatteryThreshold = LowBatteryThreshold,
        HomeScreenType = HomeScreenType, HomeScreenSlot = HomeScreenSlot,
        BannerImageState = BannerImageState, BannerPosition = BannerPosition,
        BannerScrollDirection = BannerScrollDirection, BannerImageIndex = BannerImageIndex,
        VisualizerState = VisualizerState, VisualizerType = VisualizerType,
        MediaInformationState = MediaInformationState, AudioPosition = AudioPosition,
        AnimationStates = AnimationStates?.ToArray(), ImageStates = ImageStates?.ToArray(),
        DialActiveMode = DialActiveMode, DialModeStates = DialModeStates?.ToArray(),
        SystemInfoItemTypes = SystemInfoItemTypes?.ToArray(),
        SystemInfoItemPositions = SystemInfoItemPositions?.ToArray(),
        SystemInfoSlideSwitchInterval = SystemInfoSlideSwitchInterval,
        SystemInfoTemperatureFormat = SystemInfoTemperatureFormat,
        SystemInfoTimeFormat = SystemInfoTimeFormat,
        SystemInfoNotificationFlags = SystemInfoNotificationFlags,
        HardwareHomeScreenParameter = HardwareHomeScreenParameter?.ToArray(),
    };

    public static OledProfileSettings? Merge(params OledProfileSettings?[] scopes)
    {
        OledProfileSettings? result = null;
        foreach (var scope in scopes)
        {
            if (scope is null) continue;
            result ??= new();
            result.Brightness = scope.Brightness ?? result.Brightness;
            result.Language = scope.Language ?? result.Language;
            result.TimeToHome = scope.TimeToHome ?? result.TimeToHome;
            result.TimeToDim = scope.TimeToDim ?? result.TimeToDim;
            result.ScreensaverEnabled = scope.ScreensaverEnabled ?? result.ScreensaverEnabled;
            result.ScreensaverItem = scope.ScreensaverItem ?? result.ScreensaverItem;
            result.HomeScreenActiveItem = scope.HomeScreenActiveItem ?? result.HomeScreenActiveItem;
            result.LowBatteryEnabled = scope.LowBatteryEnabled ?? result.LowBatteryEnabled;
            result.LowBatteryThreshold = scope.LowBatteryThreshold ?? result.LowBatteryThreshold;
            result.HomeScreenType = scope.HomeScreenType ?? result.HomeScreenType;
            result.HomeScreenSlot = scope.HomeScreenSlot ?? result.HomeScreenSlot;
            result.BannerImageState = scope.BannerImageState ?? result.BannerImageState;
            result.BannerPosition = scope.BannerPosition ?? result.BannerPosition;
            result.BannerScrollDirection = scope.BannerScrollDirection ?? result.BannerScrollDirection;
            result.BannerImageIndex = scope.BannerImageIndex ?? result.BannerImageIndex;
            result.VisualizerState = scope.VisualizerState ?? result.VisualizerState;
            result.VisualizerType = scope.VisualizerType ?? result.VisualizerType;
            result.MediaInformationState = scope.MediaInformationState ?? result.MediaInformationState;
            result.AudioPosition = scope.AudioPosition ?? result.AudioPosition;
            result.AnimationStates = scope.AnimationStates?.ToArray() ?? result.AnimationStates;
            result.ImageStates = scope.ImageStates?.ToArray() ?? result.ImageStates;
            result.DialActiveMode = scope.DialActiveMode ?? result.DialActiveMode;
            result.DialModeStates = scope.DialModeStates?.ToArray() ?? result.DialModeStates;
            result.SystemInfoItemTypes =
                scope.SystemInfoItemTypes?.ToArray() ?? result.SystemInfoItemTypes;
            result.SystemInfoItemPositions =
                scope.SystemInfoItemPositions?.ToArray() ?? result.SystemInfoItemPositions;
            result.SystemInfoSlideSwitchInterval =
                scope.SystemInfoSlideSwitchInterval ?? result.SystemInfoSlideSwitchInterval;
            result.SystemInfoTemperatureFormat =
                scope.SystemInfoTemperatureFormat ?? result.SystemInfoTemperatureFormat;
            result.SystemInfoTimeFormat =
                scope.SystemInfoTimeFormat ?? result.SystemInfoTimeFormat;
            result.SystemInfoNotificationFlags =
                scope.SystemInfoNotificationFlags ?? result.SystemInfoNotificationFlags;
        }
        return result;
    }

    private static void ValidateFlags(byte[]? flags, int length, string name)
    {
        if (flags is null) return;
        if (flags.Length != length || flags.Any(value => value > 1))
            throw new InvalidDataException($"{name} requires {length} boolean flag bytes.");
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

public sealed partial class CoolingPadProfileSettings
{
    public string? FanMode { get; set; }
    public int? FanTargetRpm { get; set; }
    public BladeFanCurveProfile? FanCurve { get; set; }
    public bool? LightingEnabled { get; set; }
    public string? LightingEffect { get; set; }
    public Dictionary<string, string>? LightingParameters { get; set; }
    internal void ApplySafeDefaults()
    {
        if (FanTargetRpm is < 500 or > 2700)
        {
            throw new InvalidDataException("Cooling pad fan target must be 500-2700 RPM.");
        }
        if (FanLowRpm is < 500 or > 2000 ||
            FanMidRpm is < 1500 or > 2500 ||
            FanHighRpm is < 1900 or > 3200)
        {
            throw new InvalidDataException("Cooling pad fixed-preset speeds are outside their supported ranges.");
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
