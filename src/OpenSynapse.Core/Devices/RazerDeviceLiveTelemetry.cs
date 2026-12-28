namespace OpenSynapse.Core.Devices;

// Only the foreground Blade controls and diagnostics need these extra reports.
public sealed record BladeLiveSettings(
    int? ChargeLimitPercent, bool? OneTimeFullChargeEnabled,
    BladeCpuBoostMode? CpuBoost, BladeGpuBoostMode? GpuBoost, BladeMaxFanMode? MaxFan,
    bool? CpuPowerBoostEnabled, bool? LocalDimmingEnabled,
    BladeLighting2023Effect? KeyboardEffect, BladeAdapterPowerSnapshot? AdapterPower);

public sealed record RazerDeviceLiveTelemetry(
    BladePerformanceMode? BladePerformanceMode,
    BladeFanMode? BladeFanMode,
    int? BladeFanTargetRpm,
    int? BladeCurrentFanCpuRpm,
    int? BladeCurrentFanGpuRpm,
    BladeGameModeTelemetry? BladeGameMode,
    byte? BladeKeyboardBrightness,
    int? ViperBatteryPercent,
    bool ViperWirelessLinkDown,
    IReadOnlyList<string> Errors,
    DateTimeOffset CapturedAt,
    bool BladeLightingSuspended = false)
{
    public BladeLiveSettings? BladeSettings { get; init; }
    public byte? BladeFanModeRaw { get; init; }
    // Firmware can reject the two tachometer selectors independently. Keep the
    // unsupported state on live reads too, so the page does not replace an
    // explicit "not reported" state with an unexplained missing value.
    public bool BladeCpuTachometerUnsupported { get; init; }
    public bool BladeGpuTachometerUnsupported { get; init; }
}
