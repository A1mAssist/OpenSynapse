namespace OpenSynapse.Core.Macros;

/// <summary>
/// Keyboard modifier chords that the device firmware cannot emit safely. The
/// firmware leaves the Windows key held when a raw Win chord is assigned, so
/// these bindings are played by the host as a short key sequence instead.
/// </summary>
public static class SoftwareChordShortcutCatalog
{
    private const string ActionPrefix = "chord-";

    /// <summary>The system-macro id for a firmware modifier mask and HID usage.</summary>
    public static string MacroId(byte modifierMask, byte hidUsage) =>
        SoftwareShortcutCatalog.MacroIdPrefix +
        $"{ActionPrefix}{modifierMask:X2}-{hidUsage:X2}";

    public static bool TryParseMacroId(
        string? macroId,
        out byte modifierMask,
        out byte hidUsage)
    {
        modifierMask = 0;
        hidUsage = 0;
        if (string.IsNullOrEmpty(macroId) ||
            !macroId.StartsWith(SoftwareShortcutCatalog.MacroIdPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var action = macroId[SoftwareShortcutCatalog.MacroIdPrefix.Length..];
        if (!action.StartsWith(ActionPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var suffix = action[ActionPrefix.Length..];
        if (suffix.Length != 5 || suffix[2] != '-' ||
            !byte.TryParse(suffix.AsSpan(0, 2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out modifierMask) ||
            !byte.TryParse(suffix.AsSpan(3, 2), System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out hidUsage))
        {
            return false;
        }

        return (modifierMask & 0x08) != 0 &&
            (modifierMask & ~0x0F) == 0 &&
            TryMapKey(hidUsage, out _, out _, out _);
    }

    public static SoftwareShortcutAction? ActionFor(byte modifierMask, byte hidUsage)
    {
        if ((modifierMask & 0x08) == 0 || (modifierMask & ~0x0F) != 0 ||
            !TryMapKey(hidUsage, out var virtualKey, out var extended, out var keyName))
        {
            return null;
        }

        var key = new MacroInput
        {
            Kind = MacroInputKind.Keyboard,
            VirtualKey = virtualKey,
            Extended = extended,
        };
        var steps = MacroStepFactory.CreateCombo(
            (MacroModifierKeys)(modifierMask & 0x0F), key).ToList();
        // Match the hand-written software shortcuts: leave a short gap between
        // the target key going down and the modifier release.
        var modifierCount = int.PopCount(modifierMask & 0x0F);
        if (modifierCount + 1 < steps.Count)
        {
            steps[modifierCount + 1].DelayMilliseconds = 10;
        }

        return new SoftwareShortcutAction(
            ActionPrefix + $"{modifierMask:X2}-{hidUsage:X2}",
            Describe(modifierMask, hidUsage, keyName),
            steps);
    }

    public static string Describe(byte modifierMask, byte hidUsage) =>
        TryMapKey(hidUsage, out _, out _, out var keyName)
            ? Describe(modifierMask, hidUsage, keyName)
            : $"HID 0x{hidUsage:X2}";

    internal static SoftwareShortcutAction? ActionOfId(string actionId) =>
        TryParseMacroId(SoftwareShortcutCatalog.MacroIdPrefix + actionId, out var mask, out var usage)
            ? ActionFor(mask, usage)
            : null;

    private static string Describe(byte modifierMask, byte hidUsage, string keyName)
    {
        var parts = new List<string>(5);
        if ((modifierMask & 0x01) != 0) parts.Add("Ctrl");
        if ((modifierMask & 0x02) != 0) parts.Add("Shift");
        if ((modifierMask & 0x04) != 0) parts.Add("Alt");
        if ((modifierMask & 0x08) != 0) parts.Add("Win");
        parts.Add(keyName);
        return string.Join('+', parts);
    }

    private static bool TryMapKey(
        byte hidUsage,
        out ushort virtualKey,
        out bool extended,
        out string name)
    {
        virtualKey = 0;
        extended = false;
        name = string.Empty;
        switch (hidUsage)
        {
            case >= 4 and <= 29:
                virtualKey = (ushort)('A' + hidUsage - 4);
                name = ((char)virtualKey).ToString();
                return true;
            case >= 30 and <= 38:
                virtualKey = (ushort)('1' + hidUsage - 30);
                name = ((char)virtualKey).ToString();
                return true;
            case 39:
                virtualKey = 0x30;
                name = "0";
                return true;
            case >= 58 and <= 69:
                virtualKey = (ushort)(0x70 + hidUsage - 58);
                name = $"F{hidUsage - 57}";
                return true;
            case >= 89 and <= 98:
                virtualKey = hidUsage == 98 ? (ushort)0x60 : (ushort)(0x61 + hidUsage - 89);
                name = hidUsage == 98 ? "KP 0" : $"KP {hidUsage - 88}";
                return true;
            case >= 104 and <= 115:
                virtualKey = (ushort)(0x7C + hidUsage - 104);
                name = $"F{hidUsage - 91}";
                return true;
            case >= 224 and <= 231:
                (virtualKey, extended, name) = hidUsage switch
                {
                    224 => ((ushort)0xA2, false, "Left Ctrl"),
                    225 => ((ushort)0xA0, false, "Left Shift"),
                    226 => ((ushort)0xA4, false, "Left Alt"),
                    227 => ((ushort)0x5B, true, "Left Win"),
                    228 => ((ushort)0xA3, true, "Right Ctrl"),
                    229 => ((ushort)0xA1, false, "Right Shift"),
                    230 => ((ushort)0xA5, true, "Right Alt"),
                    _ => ((ushort)0x5C, true, "Right Win"),
                };
                return true;
        }

        (virtualKey, extended, name) = hidUsage switch
        {
            40 => ((ushort)0x0D, false, "Enter"),
            41 => ((ushort)0x1B, false, "Esc"),
            42 => ((ushort)0x08, false, "Backspace"),
            43 => ((ushort)0x09, false, "Tab"),
            44 => ((ushort)0x20, false, "Space"),
            45 => ((ushort)0xBD, false, "-"),
            46 => ((ushort)0xBB, false, "="),
            47 => ((ushort)0xDB, false, "["),
            48 => ((ushort)0xDD, false, "]"),
            49 => ((ushort)0xDC, false, "\\"),
            51 => ((ushort)0xBA, false, ";"),
            52 => ((ushort)0xDE, false, "'"),
            53 => ((ushort)0xC0, false, "`"),
            54 => ((ushort)0xBC, false, ","),
            55 => ((ushort)0xBE, false, "."),
            56 => ((ushort)0xBF, false, "/"),
            57 => ((ushort)0x14, false, "Caps Lock"),
            70 => ((ushort)0x2C, true, "Print Screen"),
            71 => ((ushort)0x91, false, "Scroll Lock"),
            72 => ((ushort)0x13, false, "Pause"),
            73 => ((ushort)0x2D, true, "Insert"),
            74 => ((ushort)0x24, true, "Home"),
            75 => ((ushort)0x21, true, "Page Up"),
            76 => ((ushort)0x2E, true, "Delete"),
            77 => ((ushort)0x23, true, "End"),
            78 => ((ushort)0x22, true, "Page Down"),
            79 => ((ushort)0x27, true, "Right Arrow"),
            80 => ((ushort)0x25, true, "Left Arrow"),
            81 => ((ushort)0x28, true, "Down Arrow"),
            82 => ((ushort)0x26, true, "Up Arrow"),
            83 => ((ushort)0x90, true, "Num Lock"),
            84 => ((ushort)0x6F, true, "KP /"),
            85 => ((ushort)0x6A, false, "KP *"),
            86 => ((ushort)0x6D, false, "KP -"),
            87 => ((ushort)0x6B, false, "KP +"),
            88 => ((ushort)0x0D, true, "KP Enter"),
            99 => ((ushort)0x6E, false, "KP ."),
            _ => ((ushort)0, false, string.Empty),
        };
        return virtualKey != 0;
    }
}
