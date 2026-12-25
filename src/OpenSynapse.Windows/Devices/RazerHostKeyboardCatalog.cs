using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>Ordinary keyboard inputs use USB page 7 usages, never OBM firmware ids.</summary>
public static class RazerHostKeyboardCatalog
{
    // KeyInput rows in onLoad (6828 for 023F), in layout order. The Windows
    // key uses Left GUI for display only; Fn is a private event, not a HID usage.
    private static readonly IReadOnlyList<byte> Full = Array.AsReadOnly<byte>(
    [
        41, 58, 59, 60, 61, 62, 63, 64, 65, 66, 67, 68, 69, 70, 71, 72,
        53, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 45, 46, 42,
        43, 20, 26, 8, 21, 23, 28, 24, 12, 18, 19, 47, 48, 49,
        57, 4, 22, 7, 9, 10, 11, 13, 14, 15, 51, 52, 40,
        225, 29, 27, 6, 25, 5, 17, 16, 54, 55, 56, 229,
        224, 227, 226, 44, 230, 101, 228,
        73, 74, 75, 76, 77, 78, 82, 80, 81, 79,
        83, 84, 85, 86, 95, 96, 97, 87, 92, 93, 94, 89, 90, 91, 88, 98, 99,
    ]);

    // 0235 and 02A3 reuse a full-size bundle despite their tenkeyless hardware.
    private static readonly IReadOnlyList<byte> Tkl = Array.AsReadOnly(Full.Where(id => id is < 83 or > 99).ToArray());
    private static readonly IReadOnlyList<byte> MediaTkl = Array.AsReadOnly(Tkl.Where(id => id is not (70 or 71 or 72)).ToArray());

    public static bool IsCandidate(int productId) => GetButtonIds(productId).Count != 0;

    /// <summary>Physical HID keys, including reserved rows. Check CanAssign for the selected layer.</summary>
    public static IReadOnlyList<byte> GetButtonIds(int productId) => productId switch
    {
        0x0209 or 0x0235 or 0x0A24 => Tkl,
        0x02A3 => MediaTkl,
        0x0203 or 0x0211 or 0x0216 or 0x0221 or 0x022A or 0x022C or 0x0237 or 0x023F or 0x0293 or
        0x025E or 0x021E or 0x025D or 0x028F or 0x0294 or 0x02A1 or 0x02A2 => Full,
        _ => [],
    };

    public static bool CanAssign(int productId, byte buttonId, byte mode)
    {
        if (!TryGetHook(productId, buttonId, out _)) return false;
        if (mode != RazerHidMappingProtocol.HypershiftMode) return mode == RazerHidMappingProtocol.NormalMode;

        // disableHypershiftMapping is per product, not a blanket function-row lock.
        return buttonId switch
        {
            >= 66 and <= 69 => false, // F9-F12
            58 or 59 or 60 or 62 or 63 or 64 => productId is // F1-F3, F5-F7
                0x0293 or 0x025E or 0x025D or 0x028F or 0x0294 or 0x02A1 or 0x02A2 or 0x02A3,
            101 => productId is 0x0211 or 0x021E or 0x028F or 0x0294 or 0x02A1 or 0x02A2 or 0x02A3,
            _ => true,
        };
    }

    public static bool TryGetHook(int productId, byte buttonId, out (ushort ScanCode, ushort Flag) hook)
    {
        hook = default;
        // Pause requires E1 1D. The macro table also aliases it to E0 46 (Break),
        // which must never be hooked in its place. Windows has no assignable HID.
        if (buttonId is 72 or 227 || !GetButtonIds(productId).Contains(buttonId)) return false;
        // Both bundles mark Esc and F1-F5 isEnabled:false on both layers.
        if (productId is 0x0235 or 0x0237 && buttonId is 41 or (>= 58 and <= 62)) return false;

        if (!RazerHidUsageMapping.TryGetScancode(buttonId, out var scan) ||
            scan is not (>= 1 and <= 0x7F or >= 0xE001 and <= 0xE07F) ||
            !RazerHidUsageMapping.TryGetUsage(scan, out var usage) || usage != buttonId) return false;

        hook = ((ushort)(scan & 0xFF), (ushort)(scan > 0xFF ? 2 : 0));
        return true;
    }

    public static bool TryResolveInput(int productId, BladeMappingInputEvent input, out byte buttonId)
    {
        buttonId = 0;
        // The filter carries break and E0 separately, unlike the macro stream.
        if (input.Kind != BladeMappingInputKind.Keyboard || input.Code is <= 0 or > 0x7F ||
            !RazerHidUsageMapping.TryGetUsage(input.Code | (input.Extended ? 0xE000 : 0), out var usage) ||
            !TryGetHook(productId, usage, out var hook) ||
            hook.ScanCode != input.Code || (hook.Flag == 2) != input.Extended) return false;

        buttonId = usage;
        return true;
    }

    public static RazerHidButtonAssignment DefaultAssignment(int productId, byte buttonId, byte mode)
    {
        if (mode > RazerHidMappingProtocol.HypershiftMode) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!GetButtonIds(productId).Contains(buttonId)) throw new ArgumentOutOfRangeException(nameof(buttonId));

        // A hook installed for the other layer must pass this physical key through unchanged.
        return new(buttonId, mode, RazerHidMappingFunctions.KeyCode, [0, buttonId]);
    }
}
