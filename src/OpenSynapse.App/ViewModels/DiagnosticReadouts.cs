using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

// Presentation only. A partial read must never become the input to profile application.
internal sealed class DiagnosticReadouts
{
    private RazerDeviceTelemetry? _full;
    private string? _viperId;
    internal RazerDeviceTelemetry? Current { get; private set; }

    internal RazerDeviceTelemetry Capture(IReadOnlyList<DeviceDescriptor> devices, RazerDeviceTelemetry full)
    {
        // Localization replays the last full reading, not a new hardware sample.
        if (ReferenceEquals(full, _full) && Current is { } current) return current;
        var viperId = devices.FirstOrDefault(device => device.ProtocolFamily == DeviceProtocolFamilies.Viper)?.Id;
        var next = full;
        if (full.ViperWirelessLinkDown && viperId is not null &&
            StringComparer.OrdinalIgnoreCase.Equals(viperId, _viperId) && Current?.ViperBatteryPercent is int battery)
        {
            // The full-read cache can predate the last live battery sample.
            next = full with { ViperBatteryPercent = battery, CapabilitySummaries = null };
        }
        _viperId = viperId;
        _full = full;
        return Current = next;
    }

    internal bool ApplyLive(RazerDeviceLiveTelemetry live, DeviceQueryStatus status)
    {
        if (Current is not { } current) return false;
        if (live.BladeSupport is { } support && support != current.BladeSupport)
        {
            if (current.BladeSupport is { } discovered && !discovered.Matches(support.Device)) return false;
            current = RazerDeviceTelemetryMerge.ApplyBladeSupport(current, support);
        }
        // Use the reconciled warnings: a timeout cannot resolve a known zone split.
        var warnings = status.ThermalWarnings.ToArray();
        var settings = live.BladeSettings;
        var next = current with
        {
            BladeChargeLimitPercent = settings?.ChargeLimitPercent ?? current.BladeChargeLimitPercent,
            BladeOneTimeFullChargeEnabled = settings?.OneTimeFullChargeEnabled ?? current.BladeOneTimeFullChargeEnabled,
            BladeCpuBoostMode = settings?.CpuBoost ?? current.BladeCpuBoostMode,
            BladeGpuBoostMode = settings?.GpuBoost ?? current.BladeGpuBoostMode,
            BladeMaxFanMode = settings?.MaxFan ?? current.BladeMaxFanMode,
            BladeCpuPowerBoostEnabled = settings?.CpuPowerBoostEnabled ?? current.BladeCpuPowerBoostEnabled,
            BladeLocalDimmingEnabled = settings?.LocalDimmingEnabled ?? current.BladeLocalDimmingEnabled,
            BladeAdapterPower = settings?.AdapterPower ?? current.BladeAdapterPower,
            BladeKeyboardEffect = live.BladeLightingSuspended ? current.BladeKeyboardEffect :
                settings?.KeyboardEffect ?? current.BladeKeyboardEffect,
            BladePerformanceMode = live.BladePerformanceMode,
            BladePerformanceModeConflict = warnings.Contains(BladeCapabilityErrors.FanZonesPerformanceMismatch),
            BladeFanMode = live.BladeFanMode,
            BladeFanModeRaw = live.BladeFanModeRaw,
            BladeFanModeConflict = warnings.Contains(BladeCapabilityErrors.FanZonesFanMismatch),
            BladeFanTargetRpm = live.BladeFanTargetRpm,
            BladeCurrentFanCpuRpm = live.BladeCurrentFanCpuRpm,
            BladeCurrentFanGpuRpm = live.BladeCurrentFanGpuRpm,
            BladeCpuTachometerUnsupported = live.BladeCpuTachometerUnsupported,
            BladeGpuTachometerUnsupported = live.BladeGpuTachometerUnsupported,
            BladeGameMode = live.BladeGameMode,
            BladeKeyboardBrightness = live.BladeLightingSuspended ? current.BladeKeyboardBrightness : live.BladeKeyboardBrightness,
            BladeLightingSuspended = live.BladeLightingSuspended,
            ViperBatteryPercent = live.ViperWirelessLinkDown ? current.ViperBatteryPercent : live.ViperBatteryPercent,
        };
        if (current.BladeHidContended) next = RazerDeviceTelemetryMerge.KeepLastBladeValues(next, current);
        if (next == Current) return false;
        // DeviceRowViewModel recalculates the counts from the projected values.
        Current = next with { CapabilitySummaries = null };
        return true;
    }
}
