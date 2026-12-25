namespace OpenSynapse.Windows.Protocols;

internal static class RazerHidKeyNames
{
    /// <summary>USB HID usage name, or null when the usage is not a keyboard key.</summary>
    internal static string? Describe(byte hid) => hid switch
    {
        100 => "Non-US backslash",
        101 => "Menu",
        135 => "Ro",
        136 => "Katakana / Hiragana",
        137 => "Yen",
        138 => "Henkan",
        139 => "Muhenkan",
        144 => "Hangul",
        145 => "Hanja",
        _ => RazerHidMappingActions.Keys.FirstOrDefault(key => key.Hid == hid).Name,
    };
}
