using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// AudioKrystalT2 (Kraken V3 / HyperSense) lighting from the official
/// AudioKrakenDevice bundle: a 37-byte command padded to the 62-byte MI_03
/// output report. The effect bytes match the bundle's setChromaEffect.
/// </summary>
internal static class RazerKrystalT2LightingProtocol
{
    private static readonly PackJson Layout = TrustedHidData.Load("razer-krystal")
        .Object("products", "interface", "outputLength", "forceChroma", "effectColor");
    internal static readonly FrozenDictionary<ushort, string> Products = Layout["products"].Array(1, 64)
        .Select(item => item.Object("id", "name")).ToFrozenDictionary(item => item["id"].HexId(), item => item["name"].Text());
    internal static readonly int OutputReportLength = Layout["outputLength"].Integer(RazerKrakenBaseProtocol.ReportLength, 1024);
    internal static readonly string Interface = $"MI_{Layout["interface"].Byte():X2}";
    private static readonly byte[] Force = RazerKrakenWire.Bytes(Layout["forceChroma"], 2, RazerKrakenBaseProtocol.ReportLength - 1);
    private static readonly PackJson Colors = Layout["effectColor"].Object("Off", "Static", "BreathingSingle", "Spectrum", "Custom");
    private static readonly Dictionary<RazerHidLightingEffect, bool> EffectColor = Colors.Element.EnumerateObject()
        .ToDictionary(entry => Enum.Parse<RazerHidLightingEffect>(entry.Name), entry => Colors[entry.Name].Boolean());
    internal static readonly FrozenSet<RazerHidLightingEffect> Effects = EffectColor.Keys.ToFrozenSet();

    internal static bool MatchesEndpoint(string path, int length) => length == OutputReportLength &&
        path.Contains("&" + Interface, StringComparison.OrdinalIgnoreCase);

    internal static byte[] CreateConnect() => RazerKrakenBaseProtocol.CreateFirmwareRequest();

    internal static byte[] CreateForceChroma(bool enabled) =>
        RazerKrakenWire.Frame(RazerKrakenBaseProtocol.ReportLength, Force, [enabled ? (byte)1 : (byte)0]);

    internal static byte[] CreateEffect(RazerHidLightingEffect effect, RazerHidColor? color = null) =>
        EffectColor.TryGetValue(effect, out var hasColor)
            ? RazerKraken40LightingProtocol.CreateStandardEffect(effect, hasColor ? color : null)
            : throw new NotSupportedException($"AudioKrystalT2 does not support {effect}.");

    internal static byte[] CreateFrame(RazerHidColor color) => RazerKraken40LightingProtocol.CreateStandardFrame(color);

    internal static byte[] Pad(byte[] command) => RazerKrakenBaseProtocol.PadOutputReport(command, OutputReportLength);
}
