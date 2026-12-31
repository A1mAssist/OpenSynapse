using Wire = OpenSynapse.Windows.Protocols.RazerKrakenWire.V4;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Razer Kraken V4 wired 64-byte report family, matching the "Billie" headset
/// implementation in Razer's own product bundle. Every frame is an output report
/// with the report id in byte 0, the audio transaction id in byte 2, the command
/// class and id in bytes 7 and 8, and the payload from byte 10. The bundle's
/// general commands carry an XOR checksum in byte 62; its custom frames use the
/// 0F:03 class and leave that slot zero.
/// </summary>
internal static class RazerHidKrakenV4Protocol
{
    internal const int ReportLength = 64;

    /// <summary>The Kraken V4 ring carries nine LEDs.</summary>
    private const int LedCount = 9;

    internal static IReadOnlyList<byte[]> CreateOff(bool isDongle = false, int ledCount = LedCount) =>
    [
        // The firmware's Off effect starts a transition that swallows the next
        // static frame. Render black through Static so the next colour is a
        // normal static-to-static update.
        CreateCustomFrame(new RazerHidColor(0, 0, 0), ledCount, isDongle: isDongle)[0],
        CreateEffect(RazerChromaEffect.Static, isDongle),
    ];

    /// <summary>
    /// The bundle's connect handshake is the general command 02 00 00. Synapse
    /// sends it before it issues any lighting command.
    /// </summary>
    internal static byte[] CreateConnect(bool isDongle = false) =>
        Wire.Encode(Wire.Connect, [], isDongle);

    internal static IReadOnlyList<byte[]> CreateStatic(
        RazerHidColor color,
        byte? intensity = null,
        bool isDongle = false,
        int ledCount = LedCount) =>
    [
        // The bundle writes the colour through the frame buffer, then switches the
        // ring to the static effect. Static mode reads the frame, not C0's payload.
        CreateCustomFrame(color, ledCount, intensity, isDongle)[0],
        CreateEffect(RazerChromaEffect.Static, isDongle),
    ];

    internal static IReadOnlyList<byte[]> CreateWave(byte? intensity = null, bool isDongle = false) =>
    [
        CreateEffect(RazerChromaEffect.Wave, isDongle),
    ];

    internal static IReadOnlyList<byte[]> CreateBreathing(
        RazerHidColor color,
        byte? intensity = null,
        bool isDongle = false) =>
    [
        CreateEffect(RazerChromaEffect.Breathing, isDongle, Scale(color, intensity)),
    ];

    internal static IReadOnlyList<byte[]> CreateSpectrum(bool isDongle = false) =>
    [
        CreateEffect(RazerChromaEffect.Spectrum, isDongle),
    ];

    internal static IReadOnlyList<byte[]> CreateStarlight(bool isDongle = false) =>
    [
        CreateEffect(RazerChromaEffect.Starlight, isDongle),
    ];

    internal static IReadOnlyList<byte[]> CreateFire(bool isDongle = false) =>
    [
        CreateEffect(RazerChromaEffect.Fire, isDongle),
    ];

    internal static IReadOnlyList<byte[]> CreateAudioMeter(bool isDongle = false) =>
    [
        CreateEffect(RazerChromaEffect.AudioMeter, isDongle),
    ];

    internal static IReadOnlyList<byte[]> CreateWheel(bool isDongle = false) =>
    [
        CreateEffect(RazerChromaEffect.Wheel, isDongle),
    ];

    /// <summary>
    /// AudioMabelT3C sends a single row: the bundle's frame command is
    /// [0, 0, rows - 1, 0, cols - 1] followed by the RGB triples, sent on the
    /// 0F:03 class without a checksum. A headset ring is one row, so the LED
    /// count is the column count.
    /// </summary>
    internal static IReadOnlyList<byte[]> CreateCustomFrame(
        RazerHidColor color,
        int ledCount,
        byte? intensity = null,
        bool isDongle = false)
    {
        if (ledCount < 1 || ledCount > Wire.MaxLeds)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ledCount), ledCount, $"A frame carries between 1 and {Wire.MaxLeds} LEDs.");
        }

        return [Wire.Frame(Scale(color, intensity), ledCount, isDongle)];
    }

    internal static byte[] CreateForceChroma(bool enabled, bool isDongle = false) =>
        Wire.Encode(Wire.Force, [enabled ? (byte)1 : (byte)0], isDongle);

    internal static byte[] CreateMabelChromaControl(bool enabled) =>
        Wire.Encode(Wire.Mabel, [enabled ? (byte)1 : (byte)0], true);

    internal static byte[] CreateBrightness(int percent, bool isDongle = false)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        return Wire.Encode(Wire.Brightness, [checked((byte)Math.Round(255d * clamped / 100, MidpointRounding.AwayFromZero))], isDongle);
    }

    internal static bool ExpectsResponse(ReadOnlySpan<byte> report) => Wire.ExpectsResponse(report);

    internal static bool IsCommandResponse(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response) => Wire.Matches(request, response);

    private static byte[] CreateEffect(RazerChromaEffect effect, bool isDongle, RazerHidColor? color = null)
    {
        var id = Wire.Code(effect);
        var data = color is { } value ? new byte[] { id, value.Red, value.Green, value.Blue } : [id];
        var header = Wire.Effect.ToArray();
        header[Wire.EffectLength] = checked((byte)data.Length);
        return Wire.Encode(header, data, isDongle);
    }

    private static RazerHidColor Scale(RazerHidColor color, byte? intensity)
    {
        if (intensity is not { } value || value == byte.MaxValue)
        {
            return color;
        }

        return new RazerHidColor(ScaleChannel(color.Red, value),
            ScaleChannel(color.Green, value),
            ScaleChannel(color.Blue, value));
    }

    private static byte ScaleChannel(byte channel, byte intensity) =>
        checked((byte)((channel * intensity + 127) / 255));
}
