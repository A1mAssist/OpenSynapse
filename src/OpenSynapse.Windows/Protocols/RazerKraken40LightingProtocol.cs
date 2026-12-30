using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerKraken40LightingProtocol
{
    internal static bool IsSupported(ushort productId) => productId is 0x0521 or 0x0526 or 0x0527 or 0x0554 or 0x0560;

    private static readonly PackJson Layout = RazerKrakenWire.Data["lighting40"].Object("length", "effects", "variants", "products");
    private static readonly int Length = Layout["length"].Integer(RazerHidKrakenProtocol.ReportLength, RazerHidKrakenProtocol.ReportLength);
    private static readonly PackJson Effects = Layout["effects"].Object("Off", "Static", "BreathingSingle", "BreathingDual", "Spectrum", "Custom");
    private static readonly Dictionary<RazerHidLightingEffect, byte> Codes = Effects.Element.EnumerateObject()
        .ToDictionary(e => Enum.Parse<RazerHidLightingEffect>(e.Name), e => Effects[e.Name].Byte());
    private static readonly Dictionary<string, Variant> Variants = Layout["variants"].Element.EnumerateObject()
        .ToDictionary(e => e.Name, e => new Variant(Layout["variants"][e.Name]));
    private static readonly Dictionary<ushort, Variant> Products = Layout["products"].Element.EnumerateObject()
        .ToDictionary(e => Convert.ToUInt16(e.Name, 16), e => Variants[Layout["products"][e.Name].Identifier()]);

    private sealed class Variant
    {
        internal readonly byte[] Brightness, Effect, Frame;
        internal readonly int EffectId, Leds, Count, Colors, CustomSelector;
        internal readonly bool StaticFrame;

        internal Variant(PackJson spec)
        {
            spec.Object("brightness", "effect", "frame", "leds", "effectId", "staticFrame", "count", "colors", "customSelector");
            Brightness = RazerKrakenWire.Bytes(spec["brightness"], 2, Length - 1);
            Effect = RazerKrakenWire.Bytes(spec["effect"], 3, Length);
            Frame = RazerKrakenWire.Bytes(spec["frame"], 2, Length - 3);
            Leds = spec["leds"].Integer(1, (Length - Frame.Length) / 3);
            EffectId = spec["effectId"].Integer(2, Effect.Length - 1);
            StaticFrame = spec.Has("staticFrame") && spec["staticFrame"].Boolean();
            Count = spec.Has("count") ? spec["count"].Integer(2, Effect.Length - 1) : -1;
            if (Count < 0) return;
            Colors = spec["colors"].Integer(Effect.Length, Length - 6);
            CustomSelector = spec["customSelector"].Integer(2, Effect.Length - 1);
            if (Count == EffectId || EffectId == CustomSelector || Count == CustomSelector) throw spec.Error("overlapping-effect-fields");
        }
    }

    private static Variant For(ushort productId) => Products.GetValueOrDefault(productId, Variants["standard"]);
    internal static bool UsesStaticFrame(ushort productId) => For(productId).StaticFrame;

    internal static byte[] CreateBrightness(ushort productId, byte percent)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, (byte)100);
        return RazerKrakenWire.Frame(Length, For(productId).Brightness, [(byte)((percent * 255 + 50) / 100)]);
    }

    internal static int StandardLeds => Variants["standard"].Leds;

    internal static byte[] CreateStandardEffect(RazerHidLightingEffect effect, RazerHidColor? color) =>
        CreateEffect(Variants["standard"], effect, color, null);

    internal static byte[] CreateEffect(ushort productId, RazerHidLightingSettings settings) =>
        CreateEffect(For(productId), settings.Effect, settings.Effect is RazerHidLightingEffect.Static or
            RazerHidLightingEffect.BreathingSingle or RazerHidLightingEffect.BreathingDual ? settings.Primary : null,
            settings.Effect == RazerHidLightingEffect.BreathingDual ? settings.Secondary : null);

    private static byte[] CreateEffect(Variant variant, RazerHidLightingEffect effect, RazerHidColor? primary, RazerHidColor? secondary)
    {
        if (!Codes.TryGetValue(effect, out var code)) throw new NotSupportedException("This Kraken effect has no 0x40 command.");
        var report = RazerKrakenWire.Frame(Length, variant.Effect);
        report[variant.EffectId] = code;
        if (variant.Count < 0) return report;
        if (effect == RazerHidLightingEffect.Custom) report[variant.CustomSelector] = 0;
        report[variant.Count] = (byte)(secondary.HasValue ? 2 : primary.HasValue ? 1 : 0);
        if (primary is { } first) PutColor(report, variant.Colors, first);
        if (secondary is { } second) PutColor(report, variant.Colors + 3, second);
        return report;
    }

    internal static byte[] CreateStandardFrame(RazerHidColor color) => CreateFrame(Variants["standard"], color);
    internal static byte[] CreateFrame(ushort productId, RazerHidColor color) => CreateFrame(For(productId), color);

    private static byte[] CreateFrame(Variant variant, RazerHidColor color)
    {
        var report = RazerKrakenWire.Frame(Length, variant.Frame);
        for (var i = 0; i < variant.Leds; i++) PutColor(report, variant.Frame.Length + 3 * i, color);
        return report;
    }

    private static void PutColor(byte[] report, int index, RazerHidColor color)
    {
        report[index] = color.Red;
        report[index + 1] = color.Green;
        report[index + 2] = color.Blue;
    }
}
