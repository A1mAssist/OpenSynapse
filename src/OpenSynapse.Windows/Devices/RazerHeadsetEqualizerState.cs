namespace OpenSynapse.Windows.Devices;

public sealed record RazerHeadsetEqSlot(byte Position, byte Preset, bool Custom);

public sealed record RazerHeadsetEqualizerState(byte? Preset, IReadOnlyList<byte>? Bands)
{
    public IReadOnlyList<RazerHeadsetEqSlot>? Slots { get; init; }
}
