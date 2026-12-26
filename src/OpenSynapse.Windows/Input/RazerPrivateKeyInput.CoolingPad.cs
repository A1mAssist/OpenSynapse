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

        // Verified on 0F43 with USBPcap: report 5 on MI_01 Col05 is
        // 05-46-01-03-00... for the physical fan-cycle press. Driver mode
        // (00:04 [03,00], set only while Alpha is enabled) stops firmware
        // from changing the fan itself, so the VM uses this event to drive
        // the next gear directly and restores Normal mode on exit.
        if (IsCoolingPadInput(device) && report.Length == device.InputReportByteLength &&
            report is [5, 70, 1, 3, ..] && !report[4..].ContainsAnyExcept((byte)0))
        {
            CoolingPadCycleHint?.Invoke(device.PhysicalDeviceKey);
        }
        return true;
    }
}
