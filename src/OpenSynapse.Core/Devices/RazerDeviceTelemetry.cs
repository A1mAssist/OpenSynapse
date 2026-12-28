using OpenSynapse.Core.Displays;

namespace OpenSynapse.Core.Devices;

public enum BladePerformanceMode : byte
{
    Balanced = 0x00,
    /// <summary>
    /// Wire value 0x01. Every middleware bundle names it Gaming; the 2018-2020
    /// chassis write it as Turbo in their mode table, which is the same byte.
    /// </summary>
    Gaming = 0x01,
    Performance = 0x02,
    BatterySaver = 0x03,
    Custom = 0x04,
    Silent = 0x05,
    BalancedDc = 0x06,
    Hyperboost = 0x07,
}

public static class BladePerformanceModeCycle
{
    public static BladePerformanceMode GetNext(
        BladePerformanceMode current,
        IReadOnlyList<BladePerformanceMode> orderedModes,
        IReadOnlySet<BladePerformanceMode> includedModes)
    {
        return GetNextCore(current, orderedModes, includedModes);
    }

    public static int GetNext(
        int current,
        IReadOnlyList<int> orderedRates,
        IReadOnlySet<int> includedRates) =>
        GetNextCore(current, orderedRates, includedRates);

    private static T GetNextCore<T>(
        T current,
        IReadOnlyList<T> orderedValues,
        IReadOnlySet<T> includedValues)
        where T : notnull
    {
        ArgumentNullException.ThrowIfNull(orderedValues);
        ArgumentNullException.ThrowIfNull(includedValues);
        if (orderedValues.Count == 0 || includedValues.Count == 0)
        {
            throw new ArgumentException("At least one value must be included.");
        }

        var currentIndex = -1;
        for (var index = 0; index < orderedValues.Count; index++)
        {
            if (EqualityComparer<T>.Default.Equals(orderedValues[index], current))
            {
                currentIndex = index;
                break;
            }
        }
        for (var offset = 1; offset <= orderedValues.Count; offset++)
        {
            var candidate = orderedValues[(Math.Max(currentIndex, -1) + offset) % orderedValues.Count];
            if (includedValues.Contains(candidate))
            {
                return candidate;
            }
        }

        throw new ArgumentException("The included set does not contain a supported value.", nameof(includedValues));
    }
}

public enum BladeFanMode : byte
{
    Automatic = 0x00,
    Manual = 0x01,
}

public enum BladeCpuBoostMode : byte
{
    Low = 0x00,
    Medium = 0x01,
    High = 0x02,
    Boost = 0x03,
    Undervolt = 0x04,
}

public enum BladeGpuBoostMode : byte
{
    Low = 0x00,
    Medium = 0x01,
    High = 0x02,
    Extreme = 0x03,
}

public enum BladeMaxFanMode : byte
{
    Disabled = 0x00,
    Enabled = 0x02,
}

public enum BladeNativeDisplayMode : byte
{
    Uhd = 0,
    Fhd = 1,
}

public readonly record struct BladeGameModeTelemetry(
    byte GameMode,
    byte KeyCover,
    byte Lifted);

public readonly record struct BladeSkuHardwareConfiguration(
    bool Dds,
    bool MiniLedResolution,
    bool IllegalBatterySupport,
    byte Raw);

/// <summary>Screen dim delay as the old Blade firmware reports it.</summary>
public readonly record struct BladeTimeToDimTelemetry(bool Enabled, int Seconds, byte Percentage);

/// <summary>GPU card indicator: led class, enabled flag and firmware status.</summary>
public readonly record struct BladeGpuCardDetectionTelemetry(byte LedClassId, bool Enabled, byte Status);

public sealed record ViperDpiStageTelemetry(byte Number, int X, int Y);

public sealed record ViperDpiStagesTelemetry(
    byte ActiveStage,
    IReadOnlyList<ViperDpiStageTelemetry> Stages);

public enum ViperButtonMappingLayer : byte
{
    Normal = 0,
    HyperShift = 1,
}

public enum ViperButtonMappingFunction : byte
{
    Off = 0,
    MouseButton = 1,
    KeyboardKey = 2,
    MacroTypeI = 3,
    MacroTypeII = 4,
    MacroTypeIII = 5,
    Dpi = 6,
    Profile = 7,
    Lighting = 8,
    Power = 9,
    MediaKey = 10,
    DoubleClick = 11,
    HyperShift = 12,
    KeyboardTurbo = 13,
    MouseTurbo = 14,
    MacroTypeIV = 15,
    Controller = 16,
    RazerKey = 17,
    ScrollWheelMode = 18,
    WindowsShortcut = 21,
    Perfect180 = 22,
}

public sealed record ViperButtonAssignment(
    byte ProfileId,
    byte ButtonId,
    ViperButtonMappingLayer Layer,
    ViperButtonMappingFunction Function,
    IReadOnlyList<byte> FunctionData);

public sealed record DeviceCapabilitySummary(int Available, int Supported);

public static class DeviceCapabilitySummaryCalculator
{
    public static DeviceCapabilitySummary Calculate(
        DeviceDescriptor descriptor,
        RazerDeviceTelemetry telemetry,
        IReadOnlySet<string>? declaredCapabilities = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(telemetry);
        if (declaredCapabilities is not null &&
            descriptor.ProtocolFamily is "blade-671" or "blade-710" or "blade-710-chroma" or "blade-597")
        {
            return SummarizeDeclaredBladeReads(descriptor, telemetry, declaredCapabilities);
        }

        var supportsLocalDimming =
            telemetry.BladeSkuHardwareConfiguration?.MiniLedResolution == true &&
            BladeModelCapabilities.SupportsLocalDimming(descriptor.ProductId);
        // A shared Power Mode bit reads back on models that never implemented it, so the
        // Max Fan row is counted only where the model contract admits it.
        var supportsMaxFan = BladeModelCapabilities.SupportsMaxFan(descriptor.ProductId);
        // Only models whose manifest declares startup-animation.get may count it. The
        // shared Blade report block otherwise reads on models that never exposed it.
        var supportsStartupAnimation =
            BladeModelCapabilities.SupportsStartupAnimation(descriptor.ProductId);
        var supportsNativeDisplay =
            BladeModelCapabilities.SupportsNativeDisplayMode(
                descriptor.ProductId, telemetry.BladeSkuHardwareConfiguration);
        if (descriptor.ProtocolFamily == "blade-671")
        {
            // Blade 16 (2023): its own uniform lighting reports are admitted, but the
            // 02C6 matrix lighting and panel reports are not.
            return new(
                Count(
                    Counted(telemetry.BladeKeyboardBrightness, telemetry.BladeLightingSuspended),
                    Counted(telemetry.BladeKeyboardEffect, telemetry.BladeLightingSuspended),
                    telemetry.BladePerformanceMode,
                    telemetry.BladeChargeLimitPercent,
                    telemetry.BladeCpuBoostMode,
                    telemetry.BladeGpuBoostMode,
                    supportsMaxFan ? telemetry.BladeMaxFanMode : null,
                    telemetry.BladeFanMode ?? (object?)telemetry.BladeFanModeRaw,
                    telemetry.BladeCurrentFanCpuRpm,
                    telemetry.BladeCurrentFanGpuRpm,
                    telemetry.BladeOneTimeFullChargeEnabled),
                10 + (supportsMaxFan ? 1 : 0));
        }

        return descriptor.ProtocolFamily switch
        {
            "blade-710" or "blade-710-chroma" => new(
                Count(
                    Counted(telemetry.BladeKeyboardBrightness, telemetry.BladeLightingSuspended),
                    telemetry.BladePerformanceMode,
                    telemetry.BladeChargeLimitPercent,
                    telemetry.BladeCpuBoostMode,
                    telemetry.BladeGpuBoostMode,
                    supportsMaxFan ? telemetry.BladeMaxFanMode : null,
                    telemetry.BladeLogoMode,
                    telemetry.BladeFanMode ?? (object?)telemetry.BladeFanModeRaw,
                    telemetry.BladeCurrentFanCpuRpm,
                    telemetry.BladeCurrentFanGpuRpm,
                    telemetry.BladeAdvancedFanCpuModeRaw,
                    telemetry.BladeAdvancedFanGpuModeRaw,
                    supportsStartupAnimation ? telemetry.BladeStartupAnimationEnabled : null,
                    supportsNativeDisplay ? telemetry.BladeNativeDisplayMode : null,
                    telemetry.BladeSkuHardwareConfiguration,
                    telemetry.BladeOneTimeFullChargeEnabled,
                    telemetry.BladeAdapterPower) +
                    (supportsLocalDimming && telemetry.BladeLocalDimmingEnabled is not null ? 1 : 0),
                14 + (supportsNativeDisplay ? 1 : 0) + (supportsStartupAnimation ? 1 : 0) +
                (supportsMaxFan ? 1 : 0) + (supportsLocalDimming ? 1 : 0)),
            "blade-597" => new(
                Count(
                    Counted(telemetry.BladeKeyboardBrightness, telemetry.BladeLightingSuspended),
                    telemetry.BladePerformanceMode,
                    telemetry.BladeChargeLimitPercent,
                    telemetry.BladeFanMode ?? (object?)telemetry.BladeFanModeRaw),
                4),
            "viper-184" => new(
                Count(
                    telemetry.ViperBatteryPercent,
                    telemetry.ViperPollingRateHertz,
                    telemetry.ViperDpiX,
                    telemetry.ViperIdleSeconds,
                    telemetry.ViperDpiStages,
                    telemetry.ViperLowBatteryThresholdRaw),
                6),
            _ => new(0, 0),
        };
    }

    /// <summary>
    /// Counts the Blade read rows the device page owns. A row is supported when its
    /// capability is declared and available when its telemetry value came back; a
    /// declaration alone must not inflate the available count.
    /// </summary>
    private static DeviceCapabilitySummary SummarizeDeclaredBladeReads(
        DeviceDescriptor descriptor,
        RazerDeviceTelemetry telemetry,
        IReadOnlySet<string> declaredCapabilities)
    {
        var available = 0;
        var supported = 0;
        // The user disabled lighting hardware control and another lighting app
        // owns the shared Blade feature channel. Every row on that channel is
        // suspended by choice, not failed.
        var channelSuspended =
            telemetry.BladeLightingHardwareControlDisabled && telemetry.BladeHidContended;

        void Row(bool owns, object? value, bool suspended = false, bool conflict = false)
        {
            if (!owns)
            {
                return;
            }

            supported++;
            if (!conflict && (value is not null || suspended || channelSuspended))
            {
                available++;
            }
        }

        bool Owns(string capability) => declaredCapabilities.Contains(capability);

        var powerMode = Owns(CapabilityIds.PowerModeGet);
        var sku = Owns(CapabilityIds.SkuHardwareConfigurationGet);
        var lightingSuspended =
            telemetry.BladeLightingSuspended || telemetry.BladeLightingHardwareControlDisabled;
        Row(Owns(CapabilityIds.KeyboardBrightnessGet), telemetry.BladeKeyboardBrightness,
            lightingSuspended);
        Row(Owns(CapabilityIds.KeyboardEffectGet), telemetry.BladeKeyboardEffect,
            lightingSuspended);
        Row(Owns(CapabilityIds.ThermalStateGet), telemetry.BladePerformanceMode, conflict: telemetry.BladePerformanceModeConflict);
        Row(Owns(CapabilityIds.ThermalStateGet), telemetry.BladeFanMode ?? (object?)telemetry.BladeFanModeRaw,
            conflict: telemetry.BladeFanModeConflict);
        Row(Owns(CapabilityIds.FanTargetGet), telemetry.BladeFanTargetRpm);
        Row(Owns(CapabilityIds.CurrentFanRpmGet) && !telemetry.BladeCpuTachometerUnsupported,
            telemetry.BladeCurrentFanCpuRpm);
        Row(Owns(CapabilityIds.CurrentFanRpmGet) && !telemetry.BladeGpuTachometerUnsupported,
            telemetry.BladeCurrentFanGpuRpm);
        Row(Owns(CapabilityIds.AdvancedFanModeGet), telemetry.BladeAdvancedFanCpuModeRaw);
        Row(Owns(CapabilityIds.AdvancedFanModeGet), telemetry.BladeAdvancedFanGpuModeRaw);
        Row(Owns(CapabilityIds.BoostGet), telemetry.BladeCpuBoostMode);
        Row(Owns(CapabilityIds.BoostGet), telemetry.BladeGpuBoostMode);
        Row(Owns(CapabilityIds.ChargeLimitGet), telemetry.BladeChargeLimitPercent);
        Row(powerMode && BladeModelCapabilities.SupportsMaxFan(descriptor.ProductId),
            telemetry.BladeMaxFanMode);
        Row(powerMode && BladeModelCapabilities.SupportsCpuPowerBoost(descriptor.ProductId),
            telemetry.BladeCpuPowerBoostEnabled);
        Row(powerMode, telemetry.BladeOneTimeFullChargeEnabled);
        Row(powerMode && sku &&
            telemetry.BladeSkuHardwareConfiguration?.MiniLedResolution == true &&
            BladeModelCapabilities.SupportsLocalDimming(descriptor.ProductId),
            telemetry.BladeLocalDimmingEnabled);
        Row(Owns(CapabilityIds.LogoModeGet),
            telemetry.BladeLogoMode ?? (object?)telemetry.BladeLogoEffectRaw,
            lightingSuspended);
        Row(Owns(CapabilityIds.GamingModeGet), telemetry.BladeGameMode);
        Row(Owns(CapabilityIds.StartupAnimationGet), telemetry.BladeStartupAnimationEnabled,
            lightingSuspended);
        Row(Owns(CapabilityIds.NativeDisplayModeGet) &&
            BladeModelCapabilities.SupportsNativeDisplayMode(
                descriptor.ProductId, telemetry.BladeSkuHardwareConfiguration),
            telemetry.BladeNativeDisplayMode);
        Row(sku, telemetry.BladeSkuHardwareConfiguration);
        Row(Owns(CapabilityIds.AdapterPowerGet), telemetry.BladeAdapterPower);
        Row(Owns(CapabilityIds.FnKeyGet) || Owns(CapabilityIds.FnKeySwapGet),
            telemetry.BladeFnKeyMultimediaPrimary);
        Row(Owns(CapabilityIds.McuVersionGet), telemetry.BladeMcuVersion);
        Row(Owns(CapabilityIds.AutoSleepGet), telemetry.BladeAutoSleepEnabled);
        Row(Owns(CapabilityIds.TimeToDimGet), telemetry.BladeTimeToDim);
        Row(Owns(CapabilityIds.IndicatorLedGet), telemetry.BladeIndicatorLedEnabled,
            lightingSuspended);
        Row(Owns(CapabilityIds.GpuCardDetectionGet), telemetry.BladeGpuCardDetection);
        return new(available, supported);
    }

    private static readonly object SuspendedValue = new();

    private static object? Counted(object? value, bool suspended) =>
        value ?? (suspended ? SuspendedValue : null);

    private static int Count(params object?[] values) => values.Count(value => value is not null);
}

/// <summary>
/// A discovered device keeps its page while it is present. Wireless telemetry can stop
/// answering while the mapping or settings channel still works, so an unreadable count
/// must not erase the device; 'unreadable' is a status, not absence. Unknown families
/// keep their diagnostic row as before.
/// </summary>
public static class DeviceVisibilityPolicy
{
    public static bool IsVisible(DeviceDescriptor descriptor, RazerDeviceTelemetry telemetry)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(telemetry);
        if (DeviceProtocolFamilies.IsBlade(descriptor.ProtocolFamily) ||
            descriptor.Access == DeviceAccessState.Available)
        {
            return true;
        }

        var declaredCapabilities = telemetry.DeclaredCapabilities?.GetValueOrDefault(descriptor.Id);
        var summary = telemetry.CapabilitySummaries?.GetValueOrDefault(descriptor.Id)
            ?? DeviceCapabilitySummaryCalculator.Calculate(descriptor, telemetry, declaredCapabilities);
        return summary.Supported == 0;
    }
}

public sealed record BladeAdapterPowerSnapshot(
    byte ActualLevel,
    byte RecommendedLevel,
    int? ActualWatts,
    int? RecommendedWatts)
{
    public bool IsLimitedAdapter =>
        ActualWatts is int actual && RecommendedWatts is int recommended &&
        actual > 0 && recommended > 0 && actual < recommended;
}

public sealed record BladeFanControlState(BladeFanMode Mode, int TargetRpm);

public sealed record BladeFanControlSnapshot(BladePerformanceMode PerformanceMode, BladeFanMode Mode, int CpuTargetRpm, int GpuTargetRpm)
{
    // When present, Mode is the recovery command, not a decoded hardware status.
    public byte? UnmappedFanMode { get; init; }
}

public sealed record RazerDeviceTelemetry(
    byte? BladeKeyboardBrightness,
    BladePerformanceMode? BladePerformanceMode,
    BladeFanMode? BladeFanMode,
    int? BladeFanTargetRpm,
    int? BladeChargeLimitPercent,
    int? ViperBatteryPercent,
    int? ViperPollingRateHertz,
    int? ViperDpiX,
    int? ViperDpiY,
    int? ViperIdleSeconds,
    IReadOnlyList<string> Errors,
    DateTimeOffset CapturedAt,
    BladeCpuBoostMode? BladeCpuBoostMode = null,
    BladeGpuBoostMode? BladeGpuBoostMode = null,
    BladeMaxFanMode? BladeMaxFanMode = null,
    int? BladeCurrentFanCpuRpm = null,
    int? BladeCurrentFanGpuRpm = null,
    byte? BladeAdvancedFanCpuModeRaw = null,
    byte? BladeAdvancedFanGpuModeRaw = null,
    ViperDpiStagesTelemetry? ViperDpiStages = null,
    byte? ViperLowBatteryThresholdRaw = null,
    BladeLogoMode? BladeLogoMode = null,
    byte? BladeLogoEffectRaw = null,
    BladeGameModeTelemetry? BladeGameMode = null,
    bool BladeGamingModeWritable = false,
    bool? BladeStartupAnimationEnabled = null,
    BladeNativeDisplayMode? BladeNativeDisplayMode = null,
    BladeSkuHardwareConfiguration? BladeSkuHardwareConfiguration = null,
    bool? BladeOneTimeFullChargeEnabled = null,
    bool? BladeLocalDimmingEnabled = null,
    bool? BladeCpuPowerBoostEnabled = null,
    BladeLighting2023Effect? BladeKeyboardEffect = null,
    IReadOnlyDictionary<string, DeviceCapabilitySummary>? CapabilitySummaries = null,
    bool? BladeFnKeyMultimediaPrimary = null,
    string? BladeMcuVersion = null,
    BladeAdapterPowerSnapshot? BladeAdapterPower = null,
    bool? BladeAutoSleepEnabled = null,
    BladeTimeToDimTelemetry? BladeTimeToDim = null,
    bool? BladeIndicatorLedEnabled = null,
    BladeGpuCardDetectionTelemetry? BladeGpuCardDetection = null,
    bool BladeAutoSleepWritable = false,
    bool BladeTimeToDimWritable = false,
    bool BladeIndicatorLedWritable = false,
    bool BladeGpuCardDetectionWritable = false,
    IReadOnlyDictionary<string, IReadOnlySet<string>>? DeclaredCapabilities = null,
    bool ViperWirelessLinkDown = false,
    BladeFanTargetRange? BladeFanRange = null,
    bool BladeHidContended = false,
    bool BladeLightingSuspended = false,
    bool BladeLightingHardwareControlDisabled = false,
    bool? BladeVcLed = null)
{
    public BladeReadSupport? BladeSupport { get; init; }
    // The manifest exposes one command, but firmware can reject either selector independently.
    public bool BladeCpuTachometerUnsupported { get; init; }
    public bool BladeGpuTachometerUnsupported { get; init; }
    // A model-specific status with no corresponding writable fan mode.
    public byte? BladeFanModeRaw { get; init; }

    // A contradictory pair was read successfully. Never replace it with a
    // cached mode when a later request in the same scan loses the HID channel.
    public bool BladeFanModeConflict { get; init; }
    public bool BladePerformanceModeConflict { get; init; }
}

public partial interface IRazerDeviceTelemetryReader
{
    ValueTask<RazerDeviceTelemetry> ReadAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default,
        bool readLighting = true);

    ValueTask<byte> SetBladeKeyboardBrightnessAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        byte brightness,
        CancellationToken cancellationToken = default,
        bool verifyReadback = true);

    ValueTask<byte> ReadBladeKeyboardBrightnessAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the Blade 18 vapour-chamber LED state (brightness region 38).
    /// </summary>
    ValueTask<bool> ReadBladeVcLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This telemetry reader has no vapour-chamber LED control.");

    /// <summary>
    /// Switches the Blade 18 vapour-chamber LED and verifies the readback.
    /// </summary>
    ValueTask<bool> SetBladeVcLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This telemetry reader has no vapour-chamber LED control.");

    /// <summary>
    /// Selects one of the firmware-rendered uniform effects admitted for the Blade 16 2023.
    /// Other Blade generations drive their effects through the lighting controller instead.
    /// </summary>
    ValueTask<BladeLighting2023Effect> SetBlade2023KeyboardEffectAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeLighting2023Effect effect,
        CancellationToken cancellationToken = default);

    ValueTask<BladePerformanceMode> SetBladePerformanceModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladePerformanceMode mode,
        CancellationToken cancellationToken = default,
        bool coolingPadConnected = false);

    /// <summary>
    /// Shortcut path: the same zone writes Razer sends, without the readback verify.
    /// The default falls back to the verified write so fakes keep compiling.
    /// </summary>
    ValueTask<BladePerformanceMode> SetBladePerformanceModeFastAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladePerformanceMode mode,
        CancellationToken cancellationToken = default,
        bool coolingPadConnected = false) =>
        SetBladePerformanceModeAsync(devices, mode, cancellationToken, coolingPadConnected);

    ValueTask<BladeGameModeTelemetry> SetBladeGameModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<bool> SetBladeFnKeyStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool multiFunctionPrimary,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeFanControlState> SetBladeFanAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int? cpuTargetRpm,
        int? gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeFanControlSnapshot> ReadBladeFanControlStateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeFanControlSnapshot> SetBladeFanTargetsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeFanMode mode,
        int cpuTargetRpm,
        int gpuTargetRpm,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeCpuBoostMode> SetBladeCpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeCpuBoostMode mode,
        CancellationToken cancellationToken = default);

    ValueTask<BladeGpuBoostMode> SetBladeGpuBoostModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeGpuBoostMode mode,
        CancellationToken cancellationToken = default);

    ValueTask<BladeMaxFanMode> SetBladeMaxFanModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeMaxFanMode mode,
        CancellationToken cancellationToken = default);

    ValueTask<bool> SetBladeOneTimeFullChargeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<bool> SetBladeLocalDimmingAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<bool> SetBladeCpuPowerBoostAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<bool> SetBladeStartupAnimationAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeNativeDisplayMode> SetBladeNativeDisplayModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeNativeDisplayMode mode,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeDisplayMuxStatus> ReadBladeDisplayMuxStatusAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeDisplayMuxSwitchResult> SetBladeDisplayMuxModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeDisplayMuxMode mode,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<int> SetBladeChargeLimitAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int percent,
        CancellationToken cancellationToken = default);

    ValueTask<BladeLogoMode> SetBladeLogoModeAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        BladeLogoMode mode,
        CancellationToken cancellationToken = default);

    ValueTask<bool> SetBladeAutoSleepAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<BladeTimeToDimTelemetry> SetBladeTimeToDimAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int seconds,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<bool> SetBladeIndicatorLedAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<bool> SetBladeTouchpadStatusAsync(IReadOnlyList<DeviceDescriptor> devices, bool enabled, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    ValueTask<BladeGpuCardDetectionTelemetry> SetBladeGpuCardDetectionAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<int> SetViperPollingRateAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int hertz,
        CancellationToken cancellationToken = default);

    ValueTask<(int X, int Y)> SetViperDpiAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int x,
        int y,
        CancellationToken cancellationToken = default);

    ValueTask<ViperDpiStagesTelemetry> SetViperDpiStagesAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        ViperDpiStagesTelemetry stages,
        CancellationToken cancellationToken = default);

    ValueTask<int> SetViperIdleSecondsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int seconds,
        CancellationToken cancellationToken = default);

    ValueTask<int> SetViperLowBatteryThresholdAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        int percent,
        CancellationToken cancellationToken = default);

    ValueTask<byte> SetViperBatteryChemistryAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        byte chemistry,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<IReadOnlyList<ViperButtonAssignment>> ReadViperButtonAssignmentsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<ViperButtonAssignment> SetViperButtonAssignmentAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        ViperButtonAssignment assignment,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    ValueTask<IReadOnlyList<ViperButtonAssignment>> SetViperButtonAssignmentsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        IReadOnlyList<ViperButtonAssignment> assignments,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}
