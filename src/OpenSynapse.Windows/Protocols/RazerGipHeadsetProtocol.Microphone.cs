using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGipHeadsetProtocol
{
    private sealed record MicLayout(ushort[] Commands, byte[] Presets, (double, double, double) Range, int Offset, bool Sign, bool Custom);

    private static class MicCatalog
    {
        internal static readonly HashSet<ushort> Products = ProductSet(Definition["microphoneProducts"]);
        internal static readonly Dictionary<RazerGipHeadsetDialect, MicLayout> Layouts = ByDialect("microphone", json =>
        {
            json.Object("commands", "presets", "range", "offset", "sign", "custom");
            var range = json["range"].Array(3, 3).Select(Number).ToArray();
            if (range[2] <= 0 || range[0] > range[1]) throw json["range"].Error("invalid microphone EQ range");
            return new MicLayout(json["commands"].Array(4, 4).Select(x => x.HexId()).ToArray(),
                json["presets"].Array(1, 32).Select(x => x.Byte()).ToArray(), (range[0], range[1], range[2]),
                json["offset"].Integer(0, FrameLength - 1), json["sign"].Boolean(), json["custom"].Boolean());
        });
    }

    private static MicLayout? Mic(ushort productId) => MicCatalog.Layouts.GetValueOrDefault(ResolveDialect(productId));
    public static bool SupportsMicEq(ushort productId) => MicCatalog.Products.Contains(productId);

    public static (ushort PresetRead, ushort PresetWrite, ushort BandsRead, ushort BandsWrite) MicEqCommands(ushort productId)
    {
        if (!SupportsMicEq(productId)) throw new NotSupportedException("This Xbox headset has no microphone equalizer.");
        var commands = Mic(productId)!.Commands;
        return (commands[0], commands[1], commands[2], commands[3]);
    }

    public static byte[] MicEqPresets(ushort productId) => Mic(productId)?.Presets.ToArray() ?? [];
    public static (double Minimum, double Maximum, double Step) MicEqRange(ushort productId) => Mic(productId)?.Range ?? (-5, 5, 1);
    internal static int MicEqOffset(ushort productId) => Mic(productId)!.Offset;
    internal static bool MicEqHasCustom(ushort productId) => Mic(productId)!.Custom;

    public static byte EncodeMicEqBand(ushort productId, double decibels)
    {
        if (!double.IsFinite(decibels)) throw new ArgumentOutOfRangeException(nameof(decibels));
        if (Mic(productId)?.Sign == true) return EncodeEqBand(productId, decibels);
        var (min, max, step) = MicEqRange(productId);
        return (byte)Math.Round((Math.Clamp(decibels, min, max) - min) / step);
    }

    public static double DecodeMicEqBand(ushort productId, byte value)
    {
        if (Mic(productId)?.Sign == true) return DecodeEqBand(productId, value);
        var (min, _, step) = MicEqRange(productId);
        return min + value * step;
    }
}
