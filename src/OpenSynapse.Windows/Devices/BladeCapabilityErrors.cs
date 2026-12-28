using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal static class BladeCapabilityErrors
{
    internal const string HyperBoostPowerRequired = "HyperBoost requires a verified full-power adapter.";
    internal const string FanZonesPerformanceMismatch =
        "Blade fan zones report different performance modes.";
    internal const string FanZonesFanMismatch =
        "Blade fan zones report different fan modes.";

    internal static bool IsZoneMismatch(string error) => error is
        FanZonesFanMismatch or FanZonesPerformanceMismatch;

    private const string CpuSpeed = "Current CPU fan speed";
    private const string GpuSpeed = "Current GPU fan speed";

    private static readonly IReadOnlyDictionary<string, string> CapabilityByLabel =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Keyboard brightness"] = CapabilityIds.KeyboardBrightnessGet,
            ["Keyboard effect"] = CapabilityIds.KeyboardEffectGet,
            ["Performance and fan state"] = CapabilityIds.ThermalStateGet,
            ["Performance mode"] = CapabilityIds.ThermalStateGet,
            ["Fan mode"] = CapabilityIds.ThermalStateGet,
            ["Fan target"] = CapabilityIds.FanTargetGet,
            [CpuSpeed] = CapabilityIds.CurrentFanRpmGet,
            [GpuSpeed] = CapabilityIds.CurrentFanRpmGet,
            ["CPU advanced fan mode"] = CapabilityIds.AdvancedFanModeGet,
            ["GPU advanced fan mode"] = CapabilityIds.AdvancedFanModeGet,
            ["CPU/GPU Boost"] = CapabilityIds.BoostGet,
            ["Charge limit"] = CapabilityIds.ChargeLimitGet,
            ["Power Mode Control"] = CapabilityIds.PowerModeGet,
            ["Gaming mode"] = CapabilityIds.GamingModeGet,
            ["Startup animation"] = CapabilityIds.StartupAnimationGet,
            ["Fn row behavior"] = CapabilityIds.FnKeyGet,
            ["Fn row behavior (swap)"] = CapabilityIds.FnKeySwapGet,
            ["MCU firmware version"] = CapabilityIds.McuVersionGet,
            ["Adapter power"] = CapabilityIds.AdapterPowerGet,
            ["Auto sleep"] = CapabilityIds.AutoSleepGet,
            ["Time to dim"] = CapabilityIds.TimeToDimGet,
            ["Indicator LED"] = CapabilityIds.IndicatorLedGet,
            ["GPU card detection"] = CapabilityIds.GpuCardDetectionGet,
            ["Native display mode"] = CapabilityIds.NativeDisplayModeGet,
            ["SKU hardware configuration"] = CapabilityIds.SkuHardwareConfigurationGet,
            ["Blade Logo"] = CapabilityIds.LogoModeGet,
        };

    public static bool TryGetUnsupportedCapability(string error, out string capability, out byte? fanId)
    {
        capability = string.Empty;
        fanId = null;
        if (!error.Contains("does not support this command", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var separator = error.IndexOf(':');
        if (separator <= 0) return false;
        var label = error[..separator].Trim();
        if (!CapabilityByLabel.TryGetValue(label, out var found))
        {
            return false;
        }

        capability = found;
        if (label.Equals(CpuSpeed, StringComparison.OrdinalIgnoreCase)) fanId = BladeThermalProtocol.CpuFanId;
        if (label.Equals(GpuSpeed, StringComparison.OrdinalIgnoreCase)) fanId = BladeThermalProtocol.GpuFanId;
        return true;
    }
}
