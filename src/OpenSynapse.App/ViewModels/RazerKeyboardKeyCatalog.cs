using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>Standard USB HID usage ids used by the mapping bundle for keyboard key ids.</summary>
internal static class RazerKeyboardKeyCatalog
{
    private static readonly IReadOnlyDictionary<string, byte> Hid = Build();

    public static IReadOnlyDictionary<string, byte> Resolve(
        ushort productId,
        IEnumerable<StudioKeyboardKey> keys)
    {
        var result = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        var firmwareIds = RazerHuntsmanV3ProKeys.UsesFirmwareKeyIds(productId);
        foreach (var key in keys)
        {
            if (TryGet(key.KeyName, out var id))
            {
                result[key.KeyName] = firmwareIds &&
                    RazerHuntsmanV3ProKeys.TryGetFirmwareKeyId(id, out var firmwareKeyId)
                        ? firmwareKeyId
                        : id;
            }
        }

        return result;
    }

    public static IReadOnlyDictionary<string, byte> ResolveKeypad(
        ushort productId,
        IEnumerable<StudioKeyboardKey> keys) =>
        RazerKeypadKeyCatalog.Resolve(productId, keys);

    public static bool TryGet(string name, out byte id)
    {
        if (Hid.TryGetValue(name, out id)) return true;
        return Hid.TryGetValue(Normalize(name), out id);
    }

    private static string Normalize(string value) =>
        new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static IReadOnlyDictionary<string, byte> Build()
    {
        var map = new Dictionary<string, byte>(StringComparer.OrdinalIgnoreCase)
        {
            ["0"] = 39,
            ["Esc"] = 41,
            ["Tilde"] = 53,
            ["Dash"] = 45,
            ["Equal"] = 46,
            ["Backspace"] = 42,
            // 02B9/02BA/02BB ship "Balkspace" in their studio SVG.
            ["Balkspace"] = 42,
            ["Tab"] = 43,
            ["StartSquareBracket"] = 47,
            ["EndSquareBracket"] = 48,
            ["Backslash"] = 49,
            ["Caps"] = 57,
            ["SemiColon"] = 51,
            ["Apostrophe"] = 52,
            ["Enter"] = 40,
            ["Comma"] = 54,
            ["Dot"] = 55,
            ["ForwardSlash"] = 56,
            ["Space"] = 44,
            ["PrintScreen"] = 70,
            ["ScrollLock"] = 71,
            ["PauseBreak"] = 72,
            ["Insert"] = 73,
            ["Home"] = 74,
            ["PageUp"] = 75,
            ["Delete"] = 76,
            ["End"] = 77,
            ["PageDown"] = 78,
            ["RightArrow"] = 79,
            ["LeftArrow"] = 80,
            ["DownArrow"] = 81,
            ["UpArrow"] = 82,
            ["Menu"] = 101,
            ["LeftCtrl"] = 224,
            ["LeftShift"] = 225,
            ["LeftAlt"] = 226,
            ["Window"] = 227,
            ["RightCtrl"] = 228,
            ["RightShift"] = 229,
            ["RightAlt"] = 230,
            ["NumPad"] = 83,
            ["NumPadForwardSlash"] = 84,
            ["NumPadAsterisk"] = 85,
            ["NumPadMinus"] = 86,
            ["NumPadPlus"] = 87,
            ["NumPadEnter"] = 88,
            ["NumPad0"] = 98,
            ["NumPadDot"] = 99,
        };

        for (var index = 1; index <= 9; index++)
        {
            map[index.ToString(CultureInfo.InvariantCulture)] = (byte)(29 + index);
        }

        for (var index = 0; index < 26; index++)
        {
            map[((char)('A' + index)).ToString()] = (byte)(4 + index);
        }

        for (var index = 0; index < 12; index++)
        {
            map[$"F{index + 1}"] = (byte)(58 + index);
        }

        for (var index = 1; index <= 9; index++)
        {
            map[$"NumPad{index}"] = (byte)(88 + index);
        }

        foreach (var pair in map.ToArray())
        {
            map[Normalize(pair.Key)] = pair.Value;
        }

        return map;
    }
}
