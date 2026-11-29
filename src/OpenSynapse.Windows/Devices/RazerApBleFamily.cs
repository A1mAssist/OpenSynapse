namespace OpenSynapse.Windows.Devices;

public enum RazerApBleFamily
{
    Unknown, Bastet, MabelChroma, HammerHeadV3, Valkyrie, Billie, Madeline, Legacy,
}

public static class RazerApBleFamilyCatalog
{
    // Product names and CTKD prefixes are from the iOS product-catalog, never inferred from USB PIDs.
    public static RazerApBleFamily Resolve(string name)
    {
        if (Contains("Kraken Kitty V3 Pro")) return RazerApBleFamily.Bastet;
        if (Contains("Barracuda X Chroma")) return RazerApBleFamily.MabelChroma;
        if (Contains("Hammerhead V3") || Contains("HHV3")) return RazerApBleFamily.HammerHeadV3;
        if (Contains("BlackShark V3")) return RazerApBleFamily.Valkyrie;
        if (Contains("Kraken V4")) return RazerApBleFamily.Billie;
        if (Contains("Madeline") || Contains("BCV2P")) return RazerApBleFamily.Madeline;
        if (new[] { "Barracuda", "Leviathan", "Nommo", "Hammerhead", "Kaira", "Anzu", "Opus", "BlackShark V2", "Kraken BT", "Kitty V2" }.Any(Contains))
            return RazerApBleFamily.Legacy;
        return RazerApBleFamily.Unknown;

        bool Contains(string value) => name.Contains(value, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<byte> SpeakerPresets(RazerApBleFamily family) => family switch
    {
        RazerApBleFamily.Bastet => [1, 3, 2, 31],
        RazerApBleFamily.MabelChroma => [2, 1, 3, 31],
        RazerApBleFamily.HammerHeadV3 => [0, 1, 2, 3, 4, 5, 6, 7, 8, 31],
        _ => [], // Device-specific mappings have not been recovered; retain the actual readback in the UI.
    };

    public static IReadOnlyList<byte> MicrophonePresets(RazerApBleFamily family) => family switch
    {
        RazerApBleFamily.Bastet => [32, 35, 33, 34],
        RazerApBleFamily.HammerHeadV3 => [32, 33, 34, 35, 63],
        _ => [],
    };

    public static string PresetName(byte preset) => preset switch
    {
        0 or 32 => "Default", 1 => "Game", 2 => "Music", 3 => "Movie", 4 => "Apex Legends",
        5 => "CS:GO", 6 => "Valorant", 7 => "Fortnite", 8 => "Call of Duty", 31 or 63 => "Custom",
        33 => "Mic Boost", 34 => "Broadcast", 35 => "Conference", _ => $"{preset}",
    };
}
