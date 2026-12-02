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
