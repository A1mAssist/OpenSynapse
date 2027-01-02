using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Input;

internal sealed partial class RazerPrivateKeyInput
{
    internal static event Action<string>? CoolingPadCycleHint;
    internal static event Action<string>? CoolingPadLightingCycleHint;
    internal static event Action<string, bool>? CoolingPadPowerStateChanged;

    private static bool IsCoolingPadInput(WindowsHidDiscovery.HidInterfaceDescriptor device) =>
        device.InputReportByteLength >= 4 &&
        (device.UsagePage >= 0xFF00 || device.Usage is 0x0000 or 0x0080) &&
        // A control or sibling collection being open doesn't prove we can
        // receive buttons. Only this collection carries both verified reports.
        device.DevicePath.Contains("&MI_01&COL05#", StringComparison.OrdinalIgnoreCase);

    private static bool HandleCoolingPadReport(
        WindowsHidDiscovery.HidInterfaceDescriptor device, ReadOnlySpan<byte> report)
    {
        if (device.ProductId != RazerCoolingPad.ProductId || device.VendorId != RazerVendorId) return false;

        // Verified on 0F43 with USBPcap: report 5 on MI_01 Col05 is
        // 05-46-01-03-00... for the physical fan-cycle press. Driver mode
        // (00:04 [03,00], enabled on connect) stops firmware from acting on
        // these buttons itself, so the VM uses this event to drive
        // the next gear directly and restores Normal mode on exit.
        if (IsCoolingPadInput(device) && report.Length == device.InputReportByteLength &&
            report is [5, 70, 1, 3, ..] && !report[4..].ContainsAnyExcept((byte)0))
        {
            CoolingPadCycleHint?.Invoke(device.PhysicalDeviceKey);
        }
        // Verified on 0F43 with HID capture: the lighting-cycle button is
        // report 05-46-02-03-00... on the same collection while in Driver mode.
        else if (IsCoolingPadInput(device) && report.Length == device.InputReportByteLength &&
                 report is [5, 70, 2, 3, ..] && !report[4..].ContainsAnyExcept((byte)0))
        {
            CoolingPadLightingCycleHint?.Invoke(device.PhysicalDeviceKey);
        }
        // Razer's 0F43 device definition maps coolingPad input id=9 byte1=2/3
        // byte2=8 to switchPowerState false/true. The pad keeps its USB input
        // collection alive after the physical power key, so this report is the
        // only immediate indication that its fans and lights were switched off.
        else if (IsCoolingPadInput(device) && report.Length == device.InputReportByteLength &&
                 report is [5, 9, 2, 8, ..])
        {
            CoolingPadPowerStateChanged?.Invoke(device.PhysicalDeviceKey, false);
        }
        else if (IsCoolingPadInput(device) && report.Length == device.InputReportByteLength &&
                 report is [5, 9, 3, 8, ..])
        {
            CoolingPadPowerStateChanged?.Invoke(device.PhysicalDeviceKey, true);
        }
        return true;
    }
}
