namespace OpenSynapse.Core.Storage;

public record GlobalHotkey(uint Modifiers, uint VirtualKey)
{
    public static bool IsValid(GlobalHotkey key) =>
        key.Modifiers <= 15 && (key.Modifiers & 11) != 0 &&
        key.VirtualKey is >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A or >= 0x70 and <= 0x87;

    public string Format()
    {
        var parts = new List<string>();
        if ((Modifiers & 2) != 0) parts.Add("Ctrl");
        if ((Modifiers & 1) != 0) parts.Add("Alt");
        if ((Modifiers & 4) != 0) parts.Add("Shift");
        if ((Modifiers & 8) != 0) parts.Add("Win");
        parts.Add(VirtualKey is >= 0x70 and <= 0x87 ? $"F{VirtualKey - 0x6F}" : ((char)VirtualKey).ToString());
        return string.Join(" + ", parts);
    }
}
