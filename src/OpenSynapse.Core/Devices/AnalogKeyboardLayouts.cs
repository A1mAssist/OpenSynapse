namespace OpenSynapse.Core.Devices;

public sealed record AnalogKeyboardKey(byte KeyId, string Label, int Row, double WidthUnits = 1.0);

public sealed record AnalogKeyboardLayout(
    ushort ProductId,
    string Name,
    IReadOnlyList<AnalogKeyboardKey> Keys,
    bool SupportsBottomDeadZone = false)
{
    // DeviceInfo.bottomDeadzoneConfig overrides the middleware defaults on low-profile switches.
    public ReadOnlySpan<byte> BottomDeadZonePresets => !SupportsBottomDeadZone ? [] :
        ProductId == 0x02E6 ? [10, 12, 14] : [3, 5, 8];

    public IReadOnlyList<AnalogKeyboardKey> SnapTapKeys => ProductId == 0x02EB ? RazerKeypadKeyCatalog.TartarusV2ProKeys : Keys;
    public bool CanSnapTap(byte id) => id is not (127 or 129) && SnapTapKeys.Any(key => key.KeyId == id);
}

/// <summary>
/// Physical keys from the device layouts, addressed by middleware firmware id.
/// </summary>
public static class AnalogKeyboardLayouts
{
    private static readonly IReadOnlyDictionary<ushort, AnalogKeyboardLayout> Layouts = Build();

    public static bool TryGet(ushort productId, out AnalogKeyboardLayout layout)
    {
        if (TryGetSnapTap(productId, out layout) && RazerAnalogActuationCatalog.IsSupported(productId)) return true;
        layout = null!;
        return false;
    }

    // A digital keyboard may support paired Snap Tap without any switch-depth commands.
    public static bool IsSnapTapOnly(ushort productId) =>
        TryGetSnapTap(productId, out _) && !RazerAnalogActuationCatalog.IsSupported(productId);

    public static bool TryGetSnapTap(ushort productId, out AnalogKeyboardLayout layout)
    {
        layout = null!;
        return !RazerProductAliases.IsBleAlias(productId) &&
            Layouts.TryGetValue(RazerProductAliases.Canonical(productId), out layout!);
    }

    public static AnalogKeyboardKey? ResolveInitialDisplayKey(
        AnalogKeyboardLayout layout,
        int? rememberedKeyId)
    {
        if (rememberedKeyId is >= 1 and <= byte.MaxValue)
        {
            var remembered = layout.Keys.FirstOrDefault(key => key.KeyId == rememberedKeyId);
            if (remembered is not null)
            {
                return remembered;
            }
        }

        return layout.Keys.FirstOrDefault(key => key.KeyId == 0x12) ??
            layout.Keys.FirstOrDefault();
    }

    private enum Shape { Full, Tkl, MediaTkl, LegacyMini, Mini, Mini65, Reclusa }

    private static IReadOnlyDictionary<ushort, AnalogKeyboardLayout> Build()
    {
        AnalogKeyboardLayout[] layouts =
        [
            Create(0x02A6, "Huntsman V3 Pro", Shape.Full),
            Create(0x02A7, "Huntsman V3 Pro TKL", Shape.Tkl),
            Create(0x02B0, "Huntsman V3 Pro Mini", Shape.LegacyMini),
            Create(0x02CC, "BlackWidow V4 Low-profile HyperSpeed", Shape.Full),
            Create(0x02CF, "Huntsman V3 Pro 8KHz", Shape.Full, true),
            Create(0x02D0, "Huntsman V3 Pro Tenkeyless 8KHz", Shape.MediaTkl, true),
            Create(0x02D1, "Huntsman V3 Pro Mini 8KHz", Shape.Mini, true),
            Create(0x02D4, "BlackWidow V4 Low-profile Tenkeyless HyperSpeed", Shape.MediaTkl),
            Create(0x02D7, "BlackWidow V4 Tenkeyless HyperSpeed", Shape.MediaTkl),
            Create(0x02D8, "Huntsman Signature Edition", Shape.MediaTkl, true),
            Create(0x02E3, "Reclusa X Mini 65%", Shape.Mini65),
            Create(0x02E4, "Huntsman V3 HE Magnetic Mini 65% 8KHz", Shape.Mini65, true),
            Create(0x02E5, "Huntsman V3 Tenkeyless 8KHz", Shape.Tkl, true),
            Create(0x02E6, "Huntsman V3 Pro Low-Profile Tenkeyless 8KHz", Shape.MediaTkl, true),
            Create(0x02EA, "Huntsman V3 HE Magnetic Tenkeyless 8KHz", Shape.Tkl, true),
            new(0x02EB, "Tartarus V2 Pro", RazerKeypadKeyCatalog.TartarusV2ProKeys
                .Where(key => RazerKeypadKeyCatalog.IsTartarusV2ProAnalogKey(key.KeyId)).ToArray(), true),
            Create(0x02F4, "Reclusa Mini 65%", Shape.Reclusa, true),
        ];
        return layouts.ToDictionary(layout => layout.ProductId);
    }

    private static AnalogKeyboardLayout Create(
        ushort productId,
        string name,
        Shape shape,
        bool supportsBottomDeadZone = false)
    {
        var includeNumpad = shape == Shape.Full;
        var includeNavigation = shape is Shape.Full or Shape.Tkl or Shape.MediaTkl;
        var compact65 = shape is Shape.Mini65 or Shape.Reclusa;
        var keys = new List<AnalogKeyboardKey>(includeNumpad ? 104 : 88);
        var row = 0;
        if (includeNavigation)
        {
            Row(keys, row++, (110, "Esc"), (112, "F1"), (113, "F2"), (114, "F3"), (115, "F4"),
                (116, "F5"), (117, "F6"), (118, "F7"), (119, "F8"), (120, "F9"),
                (121, "F10"), (122, "F11"), (123, "F12"));
            if (shape != Shape.MediaTkl)
            {
                Append(keys, row - 1, (124, "PrtSc"), (125, "ScrLk"), (126, "Pause"));
            }
            if (includeNumpad)
            {
                Append(keys, row - 1, (90, "Num Lock"), (95, "Num /"), (100, "Num *"), (105, "Num -"));
            }
        }

        Row(keys, row++, shape == Shape.Mini || compact65 ? (110, "Esc") : (1, "`"),
            (2, "1"), (3, "2"), (4, "3"), (5, "4"), (6, "5"),
            (7, "6"), (8, "7"), (9, "8"), (10, "9"), (11, "0"), (12, "-"), (13, "="),
            (15, "Backspace", 2.0));
        if (shape == Shape.Mini65) Append(keys, row - 1, (75, "Ins"));
        if (shape == Shape.Reclusa) Append(keys, row - 1, (76, "Del"));
        if (includeNavigation)
        {
            Append(keys, row - 1, (75, "Insert"), (80, "Home"), (85, "Page Up"));
        }
        if (includeNumpad)
        {
            Append(keys, row - 1, (91, "Num 7"), (96, "Num 8"), (101, "Num 9"), (106, "Num +"));
        }

        Row(keys, row++, (16, "Tab", 1.5), (17, "Q"), (18, "W"), (19, "E"), (20, "R"),
            (21, "T"), (22, "Y"), (23, "U"), (24, "I"), (25, "O"), (26, "P"),
            (27, "["), (28, "]"), (29, "\\", 1.5));
        if (shape == Shape.Mini65) Append(keys, row - 1, (76, "Del"));
        if (shape == Shape.Reclusa) Append(keys, row - 1, (85, "PgUp"));
        if (includeNavigation) Append(keys, row - 1, (76, "Delete"), (81, "End"), (86, "Page Down"));
        if (includeNumpad) Append(keys, row - 1, (92, "Num 4"), (97, "Num 5"), (102, "Num 6"));

        Row(keys, row++, (30, "Caps", 1.75), (31, "A"), (32, "S"), (33, "D"), (34, "F"),
            (35, "G"), (36, "H"), (37, "J"), (38, "K"), (39, "L"), (40, ";"), (41, "'"),
            (43, "Enter", 2.25));
        if (shape == Shape.Mini65) Append(keys, row - 1, (85, "PgUp"));
        if (shape == Shape.Reclusa) Append(keys, row - 1, (86, "PgDn"));
        if (includeNumpad)
        {
            Append(keys, row - 1, (93, "Num 1"), (98, "Num 2"), (103, "Num 3"), (108, "Num Enter"));
        }

        Row(keys, row++, (44, "Shift", 2.25), (46, "Z"), (47, "X"), (48, "C"), (49, "V"),
            (50, "B"), (51, "N"), (52, "M"), (53, ","), (54, "."), (55, "/"),
            (57, "Shift", compact65 ? 1.75 : 2.75));
        if (shape == Shape.Mini65) Append(keys, row - 1, (83, "Up"), (86, "PgDn"));
        if (shape == Shape.Reclusa) Append(keys, row - 1, (83, "Up"));
        if (includeNavigation)
        {
            Append(keys, row - 1, (83, "Up"));
        }
        if (includeNumpad)
        {
            Append(keys, row - 1, (99, "Num 0"), (104, "Num ."));
        }

        Row(keys, row, (58, "Ctrl", 1.25));
        if (shape != Shape.Reclusa) Append(keys, row, (127, "Win", 1.25));
        Append(keys, row, (60, "Alt", 1.25),
            (61, "Space", 6.25), (62, "Alt", compact65 ? 1.0 : 1.25));
        if (!compact65) Append(keys, row, (129, "Menu", 1.25));
        Append(keys, row, (64, "Ctrl", compact65 ? 1.0 : 1.25));
        if (includeNavigation || compact65)
        {
            Append(keys, row, (79, "Left"), (84, "Down"), (89, "Right"));
        }

        return new AnalogKeyboardLayout(productId, name, keys, supportsBottomDeadZone);
    }

    private static void Row(List<AnalogKeyboardKey> keys, int row, params KeySpec[] entries)
    {
        foreach (var entry in entries)
        {
            keys.Add(new AnalogKeyboardKey(entry.KeyId, entry.Label, row, entry.WidthUnits));
        }
    }

    private static void Append(List<AnalogKeyboardKey> keys, int row, params KeySpec[] entries) =>
        Row(keys, row, entries);

    private readonly record struct KeySpec(byte KeyId, string Label, double WidthUnits)
    {
        public static implicit operator KeySpec((int KeyId, string Label) entry) =>
            new((byte)entry.KeyId, entry.Label, 1.0);

        public static implicit operator KeySpec((int KeyId, string Label, double WidthUnits) entry) =>
            new((byte)entry.KeyId, entry.Label, entry.WidthUnits);
    }
}
