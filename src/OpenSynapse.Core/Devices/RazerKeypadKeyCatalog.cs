using System.Globalization;
using OpenSynapse.Core.Lighting;

namespace OpenSynapse.Core.Devices;

/// <summary>
/// Razer keypads expose numbered SVG selection paths instead of named keys. The 022B/0244
/// firmware table puts the 12 main keys at 64..75, seven thumb keys at 80..86, the scroll
/// click at 3 and the bottom thumb key at 96. The 02EB Tartarus V2 Pro is a separate
/// 27-key table: three six-key rows, one five-key row and a four-key bottom row, using
/// the generic Razer keyboard firmware ids.
/// </summary>
public static class RazerKeypadKeyCatalog
{
    // 022B/0244 report 64..75 (main pad), 80..86 (thumb row), 3 (scroll click),
    // 60 (Alt) and 96 (Space). These are firmware ids, not HID usages. The value
    // is the key each physical switch emits in the product's default layout
    // (0244 BUTTON_LIST: KEY_1..KEY_SPACEBAR).
    private static readonly IReadOnlyDictionary<byte, byte> TartarusDefaultHidUsages =
        new Dictionary<byte, byte>
        {
            [64] = 30,  // KEY_1
            [65] = 31,  // KEY_2
            [66] = 32,  // KEY_3
            [67] = 33,  // KEY_4
            [80] = 34,  // KEY_5, first thumb key
            [68] = 43,  // KEY_TAB
            [69] = 20,  // KEY_Q
            [70] = 26,  // KEY_W
            [71] = 8,   // KEY_E
            [81] = 21,  // KEY_R
            [72] = 57,  // KEY_CAPS_LOCK
            [73] = 4,   // KEY_A
            [74] = 22,  // KEY_S
            [75] = 7,   // KEY_D
            [82] = 9,   // KEY_F
            [83] = 225, // KEY_LEFT_SHIFT
            [84] = 29,  // KEY_Z
            [85] = 27,  // KEY_X
            [86] = 6,   // KEY_C
            // 0x03/0x60/0x96 are the scroll click, Alt and the bottom thumb key.
            // The bundle order conflicts with the SVG selection order for those
            // three, so they stay unbound instead of binding V to Space.
        };

    // 02EB groupList / Studio sel1..sel27 order. FwIDs come from the bundle's
    // InputIDToMapping_Keyboard_Generic NormalMode table, not its LED matrix.
    public static IReadOnlyList<AnalogKeyboardKey> TartarusV2ProKeys { get; } =
    [
        new(1, "`", 0), new(2, "1", 0), new(3, "2", 0), new(4, "3", 0), new(5, "4", 0), new(6, "5", 0),
        new(16, "Tab", 1), new(17, "Q", 1), new(18, "W", 1), new(19, "E", 1), new(20, "R", 1), new(21, "T", 1),
        new(30, "Caps Lock", 2), new(31, "A", 2), new(32, "S", 2), new(33, "D", 2), new(34, "F", 2), new(35, "G", 2),
        new(44, "Shift", 3), new(46, "Z", 3), new(47, "X", 3), new(48, "C", 3), new(49, "V", 3),
        new(58, "Ctrl", 4), new(50, "B", 4), new(24, "I", 4), new(61, "Space", 4),
    ];

    public static IReadOnlyList<byte> TartarusV2ProMappingIds { get; } =
        Array.AsReadOnly(TartarusV2ProKeys.Select(key => key.KeyId).ToArray());

    // Three thumb inputs are ordinary KeyInput switches, not AnalogInput.
    public static bool IsTartarusV2ProAnalogKey(byte id) =>
        id is not (58 or 50 or 24) && TartarusV2ProMappingIds.Contains(id);

    /// <summary>
    /// 022B/0244 expose the wheel and D-pad outside the numbered SVG selection paths.
    /// The keypad bundle maps ScrollClick to firmware id 3, ScrollUp/ScrollDown to
    /// 9/10, the four D-pad directions to 44..47 (0x2C..0x2F) and Alt to 60 (0x3C).
    /// 02EB adds Fn 59 (0x3B), Profile Cycle 217 (0xD9), Keymap Cycle 218 (0xDA)
    /// and the right-stick click 219 (0xDB).
    /// </summary>
    public static IReadOnlyList<byte> ExtraButtonIds(ushort productId) =>
        productId switch
        {
            0x022B or 0x0244 => [0x03, 0x09, 0x0A, 0x2C, 0x2D, 0x2E, 0x2F, 0x3C],
            // Fn, profile/keymap cycle and stick press are excluded by the device mapping UI.
            0x02EB => [],
            // Diagonals are combinations of two arrow inputs, not independent buttons.
            0x0111 =>
                [0xE0, 0xE1, 0xE3, 0xE4, 0xE5, 0xF0, 0xF1, 0xF2, 0xF3],
            0x0113 or 0x0201 or 0x0207 or 0x0208 =>
                [0xE0, 0xE1, 0xF0, 0xF1, 0xF2, 0xF3],
            _ => [],
        };

    public static IReadOnlyDictionary<string, byte> Resolve(
        ushort productId,
        IEnumerable<StudioKeyboardKey> keys)
    {
        ArgumentNullException.ThrowIfNull(keys);
        var result = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        // shortcut: 022B/0244 share Razer's keypad firmware table; 02EB has its own.
        var firmwareIds = productId is 0x022B or 0x0244 or 0x02EB;
        foreach (var key in keys)
        {
            if (key.KeyName.Equals("scroll", StringComparison.OrdinalIgnoreCase))
            {
                result[key.KeyName] = 3;
                continue;
            }

            if (key.KeyName.StartsWith("key", StringComparison.OrdinalIgnoreCase) &&
                byte.TryParse(key.KeyName.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var id) &&
                id > 0)
            {
                result[key.KeyName] = firmwareIds ? KeypadFirmwareId(productId, key.PathId, id) : id;
            }
        }

        return result;
    }

    /// <summary>
    /// Converts a 022B/0244 mapping row id (firmware id) to the HID usage the
    /// physical key emits by default. Wheel, D-pad and the unresolved bottom-row
    /// ids return false so they cannot fall through to the HID table.
    /// </summary>
    public static bool TryGetDefaultHidUsage(
        ushort productId,
        byte firmwareId,
        out byte hidUsage)
    {
        hidUsage = 0;
        return productId is 0x022B or 0x0244 &&
            TartarusDefaultHidUsages.TryGetValue(firmwareId, out hidUsage);
    }

    // The 3x4 main pad is SPAD_NUM_1..12 (64..75), the seven thumb keys are HPAD_NUM_1..7 (80..86),
    // the scroll click is 3, and the bottom thumb key is 96.
    private static byte KeypadFirmwareId(ushort productId, string pathId, byte fallback)
    {
        if (!pathId.StartsWith("selection-", StringComparison.Ordinal) ||
            !int.TryParse(pathId.AsSpan("selection-".Length), NumberStyles.None,
                CultureInfo.InvariantCulture, out var selection))
        {
            return fallback;
        }

        if (productId == 0x02EB)
        {
            return selection > 0 && selection <= TartarusV2ProMappingIds.Count
                ? TartarusV2ProMappingIds[selection - 1]
                : fallback;
        }

        return selection switch
        {
            >= 1 and <= 4 => (byte)(63 + selection),
            5 => 80,
            >= 6 and <= 9 => (byte)(62 + selection),
            10 => 81,
            >= 11 and <= 14 => (byte)(61 + selection),
            15 => 82,
            >= 16 and <= 19 => (byte)(67 + selection),
            20 => 3,
            21 => 96,
            _ => fallback,
        };
    }
}
