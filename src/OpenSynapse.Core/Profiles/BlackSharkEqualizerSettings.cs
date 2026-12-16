namespace OpenSynapse.Core.Profiles;

public sealed record BlackSharkEqualizerCurve(int[] Levels, bool Custom);

// AudioValkyrie addresses physical positions independently of the preset or cloud id stored there.
public sealed class BlackSharkEqualizerSettings
{
    public const int SlotCount = 9;
    public const int BandCount = 10;
    public const int MaxGain = 6;

    public byte? ActiveSlot { get; set; }
    public Dictionary<byte, BlackSharkEqualizerCurve> Curves { get; set; } = [];

    public BlackSharkEqualizerSettings Clone() => new()
    {
        ActiveSlot = ActiveSlot,
        Curves = Curves.ToDictionary(entry => entry.Key, entry => entry.Value with { Levels = entry.Value.Levels.ToArray() }),
    };

    public void Validate()
    {
        if (ActiveSlot >= SlotCount || Curves is null || Curves.Any(entry => entry.Key >= SlotCount ||
            entry.Value?.Levels is not { Length: BandCount } levels || levels.Any(db => db is < -MaxGain or > MaxGain)))
            throw new InvalidDataException("Invalid BlackShark speaker EQ slot or ten-band curve.");
    }
}

/// <summary>
/// BlackShark V3 Pro's independent microphone EQ. Presets are the five ids from the
/// 0576 bundle; custom accepts ten bands with a wider -12..+12 dB range than speaker EQ.
/// </summary>
public sealed class BlackSharkMicEqualizerSettings
{
    public const int BandCount = 10;
    public const int MaxGain = 12;
    public const byte DefaultPreset = 32;
    public const byte FlatPreset = 33;
    public const byte BroadcastPreset = 34;
    public const byte EsportsPreset = 35;
    public const byte CustomPreset = 255;

    public byte Preset { get; set; } = BroadcastPreset;
    public int[] Levels { get; set; } = new int[BandCount];

    public BlackSharkMicEqualizerSettings Clone() => new()
    {
        Preset = Preset,
        Levels = Levels is { Length: BandCount } ? Levels.ToArray() : Levels?.ToArray() ?? [],
    };

    public static bool IsKnownPreset(byte preset) =>
        preset is DefaultPreset or FlatPreset or BroadcastPreset or EsportsPreset or CustomPreset;

    public void Validate()
    {
        if (!IsKnownPreset(Preset) || Levels is not { Length: BandCount } levels ||
            levels.Any(db => db is < -MaxGain or > MaxGain))
        {
            throw new InvalidDataException("Invalid BlackShark microphone EQ preset or ten-band curve.");
        }
    }
}
