using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Razer HID reports can be crossed by another app that shares the same feature
/// endpoint. Those messages are useful in the log but meaningless on the overview,
/// so map them to one actionable sentence and keep the protocol dump in Diagnostics.
/// </summary>
internal static class DeviceErrorPresenter
{
    private static readonly string[] ChannelContentionMarkers =
    [
        "No matching response",
        "did not answer",
        "device is busy",
        "stale busy receipt",
        "response validation failed",
    ];

    internal static bool IsChannelContention(string message) =>
        ChannelContentionMarkers.Any(marker =>
            message.Contains(marker, StringComparison.OrdinalIgnoreCase));

    internal static string Format(Exception exception) => Format(RuntimeErrors.Format(exception));

    internal static string Format(string detail) =>
        RazerEndpointContentionException.IsLightingConflict(detail) ? AppStrings.Text("RazerHidLightingContention") :
        IsChannelContention(detail) ? AppStrings.Text("DeviceChannelBusyForUser") : FormatBladeModes(detail);

    internal static string FormatBladeModes(string detail)
    {
        if (detail.Contains(BladeCapabilityErrors.HyperBoostPowerRequired, StringComparison.Ordinal))
            detail = detail.Replace(BladeCapabilityErrors.HyperBoostPowerRequired,
                AppStrings.Text("BladeHyperboostPowerSource"), StringComparison.Ordinal);
        // Keep the result of a rollback and any other failures in a compound error.
        if (detail.Contains(BladeCapabilityErrors.FanZonesPerformanceMismatch, StringComparison.Ordinal))
            detail = detail.Replace(BladeCapabilityErrors.FanZonesPerformanceMismatch,
                AppStrings.Text("BladeFanZonesPerformanceMismatch"), StringComparison.Ordinal);
        if (detail.Contains(BladeCapabilityErrors.FanZonesFanMismatch, StringComparison.Ordinal))
            detail = detail.Replace(BladeCapabilityErrors.FanZonesFanMismatch,
                AppStrings.Text("BladeFanZonesFanMismatch"), StringComparison.Ordinal);
        return detail;
    }
}
