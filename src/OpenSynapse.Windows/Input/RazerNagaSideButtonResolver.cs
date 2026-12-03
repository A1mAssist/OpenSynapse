using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Keeps keyboard output usages separate from the physical mapping ids of Naga
/// side plates. Only the firmware-id reader belongs on the mapping page.
/// </summary>
public static class RazerNagaSideButtonResolver
{
    // 00B4/6120: SPAD_NUM_n keeps its input HID independently of its assigned output.
    // Firmware button ids, HID usages and Set 1 scan codes are separate namespaces.
    private static readonly (byte FirmwareButtonId, byte HidUsage, ushort ScanCode, ushort Flag)[] KeyboardInputs =
    [
        (0x40, 0x1E, 0x02, 0), (0x41, 0x1F, 0x03, 0), (0x42, 0x20, 0x04, 0),
        (0x43, 0x21, 0x05, 0), (0x44, 0x22, 0x06, 0), (0x45, 0x23, 0x07, 0),
        (0x46, 0x24, 0x08, 0), (0x47, 0x25, 0x09, 0), (0x48, 0x26, 0x0A, 0),
        (0x49, 0x27, 0x0B, 0), (0x4A, 0x2D, 0x0C, 0), (0x4B, 0x2E, 0x0D, 0),
    ];

    private static readonly IReadOnlyList<(ushort ScanCode, ushort Flag)> KeyboardHooks =
        Array.AsReadOnly(KeyboardInputs.Select(key => (key.ScanCode, key.Flag)).ToArray());

    // The bundle declares dongleId=180, bleId=181. Do not canonicalize a BLE PID here.
    public static bool SupportsDeviceScopedKeyboardInput(ushort physicalProductId) => physicalProductId == 0x00B4;

    public static IReadOnlyList<(ushort ScanCode, ushort Flag)> GetKeyboardHooks(ushort physicalProductId) =>
        SupportsDeviceScopedKeyboardInput(physicalProductId) ? KeyboardHooks : [];

    /// <summary>Resolves either key edge from the fixed device input, never from its assigned output.</summary>
    public static bool TryResolveKeyboardInput(
        ushort physicalProductId, ushort scanCode, bool extended, out byte firmwareButtonId)
    {
        firmwareButtonId = 0;
        if (!SupportsDeviceScopedKeyboardInput(physicalProductId)) return false;

        foreach (var key in KeyboardInputs)
        {
            if (key.ScanCode == scanCode && (key.Flag == 2) == extended)
            {
                firmwareButtonId = key.FirmwareButtonId;
                return true;
            }
        }
        return false;
    }

    // Display callers (button names) have no product id; identity stays unset.
    public static MacroInput? Resolve(byte hidUsage) => Resolve(0, hidUsage);

    public static MacroInput? Resolve(ushort productId, byte hidUsage)
    {
        foreach (var key in KeyboardInputs)
            if (key.HidUsage == hidUsage) return Side(productId, key.FirmwareButtonId - 63);
        return null;
    }

    /// <summary>
    /// The mapping page reports the firmware ids the side plates declare in the
    /// product bundle: SPAD_NUM_1..12 are 64..75 and HPAD_NUM_1..7 are 80..86.
    /// HID usages share the same numeric range, so firmware ids get their own reader.
    /// </summary>
    public static MacroInput? ResolveFirmware(byte buttonId) => ResolveFirmware(0, buttonId);

    public static MacroInput? ResolveFirmware(ushort productId, byte buttonId)
    {
        var panelSize = GetPanelButtonCount(productId, buttonId);
        return panelSize switch
        {
            12 => Side(productId, buttonId - 63),
            > 0 => Side(productId, buttonId - 79),
            _ => null,
        };
    }

    public static int GetPanelButtonCount(ushort productId, byte buttonId)
    {
        if (buttonId is >= 64 and <= 75)
            return RazerProductAliases.Canonical(productId) == 0x0050 ? 0 : 12;
        var smallPlateSize = productId == 0 ? 7 : RazerNagaSideButtons.SmallPlateButtonCount(productId);
        return buttonId >= 80 && buttonId < 80 + smallPlateSize ? smallPlateSize : 0;
    }

    public static bool IsNagaProduct(ushort productId, string? productName) =>
        RazerNagaSideButtons.IsNaga(0x1532, productId, productName);

    private static MacroInput Side(ushort productId, int sideButton) => new()
    {
        Kind = MacroInputKind.NagaSideButton,
        // BLE (00B5) shares the receiver's binding identity (00B4), not its input capability.
        DeviceId = RazerProductAliases.Canonical(productId),
        SideButton = sideButton,
    };
}
