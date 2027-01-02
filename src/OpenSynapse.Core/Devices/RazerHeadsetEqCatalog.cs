namespace OpenSynapse.Core.Devices;

/// <summary>Hardware preset ids and writable banks declared by each device's middleware.</summary>
public static class RazerHeadsetEqCatalog
{
    private static readonly (byte Value, string Key)[] Standard =
    [
        (0, "RazerHeadsetPresetDefault"), (7, "RazerHeadsetPresetGame"),
        (8, "RazerHeadsetPresetMusic"), (9, "RazerHeadsetPresetMovie"),
        (255, "RazerHeadsetPresetCustom"),
    ];

    private static readonly (byte Value, string Key)[] BlackShark2023 =
    [
        .. Standard,
        (250, "AwBleHeadsetEqApex"), (251, "AwBleHeadsetEqCsgo"),
        (252, "AwBleHeadsetEqValorant"), (253, "AwBleHeadsetEqFortnite"),
        (254, "Call of Duty"),
    ];

    private static readonly (byte Value, string Key)[] KittyV3 =
    [
        (1, "RazerHeadsetPresetGame"), (2, "RazerHeadsetPresetMusic"),
        (3, "RazerHeadsetPresetMovie"), (31, "RazerHeadsetPresetCustom"),
    ];

    public static IReadOnlyList<(byte Value, string Key)>? Presets(ushort productId) => productId switch
    {
        0x0555 => Array.AsReadOnly(BlackShark2023),
        0x0567 or 0x0568 or 0x056B or 0x056C or 0x056E or 0x0565 or
            0x0574 or 0x0587 or 0x0588 => Array.AsReadOnly(Standard),
        0x05B6 => Array.AsReadOnly(KittyV3),
        _ => null,
    };

    public static bool HasPresetBanks(ushort productId) =>
        UsesPositionSlots(productId) || productId is 0x0555 or 0x0567 or 0x0568 or 0x056B or 0x056C or 0x056E or 0x0565 or
            0x0574 or 0x0587 or 0x0588 or 0x05B6;

    public static bool UsesPositionSlots(ushort productId) =>
        productId is 0x0579 or 0x057A or 0x0A4E or 0x0A55 or 0x0A51 or 0x0A58 or 0x101E or 0x101F;

    // AudioMxicDevice writes levels through Uint8Array; its consumer reads them back through Int8Array.
    public static bool UsesSignedBands(ushort productId) =>
        productId is 0x0555 or 0x0567 or 0x0568 or 0x056B or 0x056C or 0x056E or 0x0565 or
            0x0574 or 0x0587 or 0x0588;

    public static bool CanEdit(ushort productId, byte preset) => productId switch
    {
        _ when UsesPositionSlots(productId) => preset < 9,
        0x0555 => preset >= 250,
        0x056B or 0x056C or 0x056E or 0x0565 => preset is 7 or 8 or 9 or 255,
        0x0567 or 0x0568 or 0x0574 or 0x0587 or 0x0588 => preset == 255,
        0x05B6 => preset == 31,
        _ => false,
    };

    public static byte EditTarget(ushort productId, byte preset) => CanEdit(productId, preset)
        ? preset : productId == 0x05B6 ? (byte)31 : (byte)255;

    public static byte Group(byte preset) => preset is >= 250 and <= 254 ? (byte)2 : (byte)1;

    public static bool IsT3Preset(ushort productId, byte preset) =>
        productId == 0x05B6 ? preset is 1 or 2 or 3 or 31 : preset <= 3;
}
