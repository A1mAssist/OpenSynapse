namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGipHeadsetProtocol
{
    public static bool SupportsMicEq(ushort productId) =>
        productId is 0x0A25 or 0x0A27 or 0x0A30 or 0x0A41 or 0x0A4D or 0x0A50;

    public static (ushort PresetRead, ushort PresetWrite, ushort BandsRead, ushort BandsWrite) MicEqCommands(ushort productId)
    {
        if (!SupportsMicEq(productId)) throw new NotSupportedException("This Xbox headset has no microphone equalizer.");
        return ResolveDialect(productId) == RazerGipHeadsetDialect.Simone
            ? ((ushort)0x088B, (ushort)0x080B, (ushort)0x0887, (ushort)0x0807)
            : ((ushort)0x1600, (ushort)0x9600, (ushort)0x1700, (ushort)0x9700);
    }

    public static byte[] MicEqPresets(ushort productId) => ResolveDialect(productId) switch
    {
        RazerGipHeadsetDialect.Simone => [0, 1, 2, 3, 4],
        RazerGipHeadsetDialect.SimoneX => [0, 1, 2, 3, 0xFF],
        RazerGipHeadsetDialect.ValkyrieT1T2 => [0x20, 0x23, 0x22, 0x21],
        _ when SupportsMicEq(productId) => [0, 1, 2, 3, 0xFF],
        _ => [],
    };

    public static (double Minimum, double Maximum, double Step) MicEqRange(ushort productId) =>
        ResolveDialect(productId) switch
        {
            RazerGipHeadsetDialect.Simone => (-5, 5, .5),
            RazerGipHeadsetDialect.ValkyrieT1T2 => (-6, 6, 1),
            _ => (-5, 5, 1),
        };

    public static byte EncodeMicEqBand(ushort productId, double decibels)
    {
        if (!double.IsFinite(decibels)) throw new ArgumentOutOfRangeException(nameof(decibels));
        var (min, max, step) = MicEqRange(productId);
        if (ResolveDialect(productId) == RazerGipHeadsetDialect.ValkyrieT1T2)
            return EncodeEqBand(productId, decibels);
        return (byte)Math.Round((Math.Clamp(decibels, min, max) - min) / step);
    }

    public static double DecodeMicEqBand(ushort productId, byte value)
    {
        if (ResolveDialect(productId) == RazerGipHeadsetDialect.ValkyrieT1T2)
            return DecodeEqBand(productId, value);
        var (min, _, step) = MicEqRange(productId);
        return min + value * step;
    }
}
