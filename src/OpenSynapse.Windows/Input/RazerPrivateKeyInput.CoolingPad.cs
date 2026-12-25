using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Input;

internal sealed partial class RazerPrivateKeyInput
{
    internal static event Action<string>? CoolingPadCycleHint;

    private static bool IsCoolingPadInput(WindowsHidDiscovery.HidInterfaceDescriptor device) =>
        device.InputReportByteLength >= 4 &&
        (device.UsagePage >= 0xFF00 || device.Usage is 0x0000 or 0x0080) &&
        (device.DevicePath.Contains("&MI_00#", StringComparison.OrdinalIgnoreCase) ||
         device.DevicePath.Contains("&MI_00&COL", StringComparison.OrdinalIgnoreCase) ||
         device.DevicePath.Contains("&MI_01&COL", StringComparison.OrdinalIgnoreCase) &&
         !device.DevicePath.Contains("&MI_01&COL01#", StringComparison.OrdinalIgnoreCase));

    private static bool HandleCoolingPadReport(
        WindowsHidDiscovery.HidInterfaceDescriptor device, ReadOnlySpan<byte> report)
    {
        if (device.ProductId != RazerCoolingPad.ProductId || device.VendorId != RazerVendorId) return false;

        // 0F43 declares report 5 and engine input (70, 1, 3), not a verified wire layout.
        // This down-only hint can shorten observation, never authorize a fan write.
        if (IsCoolingPadInput(device) && report.Length == device.InputReportByteLength &&
            report is [5, 70, 1, 3, ..] && !report[4..].ContainsAnyExcept((byte)0))
        {
            CoolingPadCycleHint?.Invoke(device.PhysicalDeviceKey);
        }
        return true;
    }
}
