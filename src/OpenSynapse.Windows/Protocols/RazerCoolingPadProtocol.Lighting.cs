using Pad = OpenSynapse.Windows.Protocols.RazerThermalAccessoryWire.Pad;

namespace OpenSynapse.Windows.Protocols;

/// <summary>One 0F:80 Chroma region record: [id, updateRate, dataType, x, y].</summary>
public readonly record struct RazerCoolingPadLightingRegion(
    byte RegionId,
    byte UpdateRate,
    byte DataType,
    byte ArrayX,
    byte ArrayY);

public sealed record RazerCoolingPadLightingState(
    byte RegionId,
    int BrightnessPercent,
    byte EffectId,
    byte Flags,
    byte Rate,
    IReadOnlyList<byte> Colors,
    IReadOnlyList<byte> EffectIds);

public static partial class RazerCoolingPadProtocol
{
    internal static byte ChromaClass => Pad.Regions.Class;

    public static byte[] CreateGetLightingRegionsRequest() => Pad.Create(Pad.Regions, []);

    public static byte[] CreateGetLightingEffectsRequest(byte regionId) => Pad.Create(Pad.Effects, [regionId]);

    public static byte[] CreateGetLightingEffectRequest(byte regionId) => Pad.Create(Pad.Effect, [Pad.Profile, regionId]);

    public static byte[] CreateGetLightingBrightnessRequest(byte regionId) => Pad.Create(Pad.Brightness, [Pad.Profile, regionId]);

    public static byte[] CreateSetLightingBrightnessRequest(byte regionId, int percent)
    {
        if (percent is < 0 or > 100) throw new ArgumentOutOfRangeException(nameof(percent));
        return Pad.Create(Pad.SetBrightness, [Pad.Profile, regionId, (byte)Math.Floor(percent / 100d * 255d)]);
    }

    public static byte[] CreateSetLightingEffectRequest(
        byte regionId,
        byte effectId,
        byte flags,
        byte rate,
        ReadOnlySpan<byte> colors)
    {
        if (colors.Length % 3 != 0) throw new ArgumentException("RGB colors must be triples.", nameof(colors));
        if (colors.Length / 3 > 24) throw new ArgumentException("At most 24 colors fit the feature report.", nameof(colors));
        return RazerMatrixWire.Extended.Encode("regional-effect", new(Storage: Pad.Profile, Zone: regionId,
            Effect: effectId, Mode: flags, Speed: rate, Count: (byte)(colors.Length / 3)), colors)
            .Create(RazerThermalAccessoryWire.Transaction);
    }

    /// <summary>Flags used by the bundle for each parameter-free quick effect.</summary>
    public static byte LightingFlagsFor(byte effectId) => Pad.Default(effectId).Flags;

    /// <summary>
    /// The pad is a single light strip, so Wave only has horizontal directions.
    /// Firmware flag 2 drives Left and flag 1 drives Right (the opposite of the
    /// original bundle's numbering). Wheel flags are 1..2 (clockwise/counter-clockwise).
    /// Other effects ignore the direction index.
    /// </summary>
    public static byte LightingFlagsFor(byte effectId, int directionIndex) => effectId switch
    {
        var id when id == Pad.Wave[0] => Pad.Wave[directionIndex == 0 ? 1 : 2],
        var id when id == Pad.Wheel[0] => Pad.Wheel[1 + Math.Clamp(directionIndex, 0, 1)],
        _ => LightingFlagsFor(effectId),
    };

    /// <summary>
    /// Maps a read-back or persisted flag to the two-option horizontal Wave UI.
    /// Old Up/Down flags (3 and 4) are no longer valid for this light bar and fall
    /// back to a horizontal option instead of exposing an unsupported direction.
    /// </summary>
    public static int LightingDirectionIndexFor(byte effectId, byte flags) => effectId switch
    {
        var id when id == Pad.Wave[0] => flags == Pad.Wave[1] ? 0 : 1,
        var id when id == Pad.Wheel[0] => flags == Pad.Wheel[2] ? 1 : 0,
        _ => 0,
    };

    /// <summary>
    /// 0F43 uses effect 9 for Fire (firmware readback: flags 0, rate 90).
    /// Effect 8 is separate and is not exposed in the cooling-pad effect list.
    /// </summary>
    public static byte LightingRateFor(byte effectId) => Pad.Default(effectId).Rate;

    /// <summary>Starlight flags are a tri-state: random, one color, or two colors.</summary>
    public static byte LightingFlagsForStarlight(bool random, bool dualColor) =>
        Pad.Starlight[random ? 0 : dualColor ? 2 : 1];

    /// <summary>Starlight rate is the bundle's 1..3 duration level.</summary>
    public static byte LightingRateForStarlight(int duration)
    {
        if (duration is < 1 or > 3) throw new ArgumentOutOfRangeException(nameof(duration));
        return (byte)duration;
    }

    public static IReadOnlyList<RazerCoolingPadLightingRegion> ParseLightingRegions(ReadOnlySpan<byte> response)
    {
        ValidateChromaResponse(response, CreateGetLightingRegionsRequest(), 1);
        var count = Math.Min(response[RazerFeatureReport.DataSizeOffset], Pad.Regions.Size);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        var regions = new List<RazerCoolingPadLightingRegion>();
        var fields = Pad.RegionRecord;
        for (var offset = 0; offset + fields.Length <= count; offset += fields.Length)
        {
            regions.Add(new RazerCoolingPadLightingRegion(
                arguments[offset + fields[0]],
                arguments[offset + fields[1]],
                arguments[offset + fields[2]],
                arguments[offset + fields[3]],
                arguments[offset + fields[4]]));
        }

        return regions;
    }

    public static IReadOnlyList<byte> ParseLightingEffectIds(ReadOnlySpan<byte> response, byte regionId = 0)
    {
        ValidateChromaResponse(response, CreateGetLightingEffectsRequest(regionId), 1);
        var count = Math.Min(response[RazerFeatureReport.DataSizeOffset], Pad.Effects.Size);
        // 0F:81 starts with the region, not an effect (rzDevice25 module 65430).
        var arguments = response.Slice(RazerFeatureReport.ArgumentsOffset, count);
        if (arguments[0] != regionId)
            throw new InvalidDataException("Cooling pad effect list did not echo the requested region.");
        return arguments[Pad.EffectsStart..]
            .ToArray()
            .Where(id => id != 0)
            .ToArray();
    }

    public static int ParseLightingBrightness(ReadOnlySpan<byte> response, byte regionId)
    {
        ValidateChromaResponse(response, CreateGetLightingBrightnessRequest(regionId), Pad.Brightness.Size);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[Pad.Region] != regionId)
        {
            throw new InvalidDataException("Cooling pad brightness reply did not echo the requested region.");
        }

        return (int)Math.Ceiling(arguments[Pad.Level] / 255d * 100d);
    }

    public static (byte EffectId, byte Flags, byte Rate, IReadOnlyList<byte> Colors)
        ParseLightingEffect(ReadOnlySpan<byte> response, byte regionId)
    {
        ValidateChromaResponse(response, CreateGetLightingEffectRequest(regionId), Pad.Colors);
        var arguments = response[RazerFeatureReport.ArgumentsOffset..];
        if (arguments[Pad.Region] != regionId)
        {
            throw new InvalidDataException("Cooling pad effect reply did not echo the requested region.");
        }

        var colorCount = arguments[Pad.Count];
        if (Pad.Colors + colorCount * 3 > Math.Min(response[RazerFeatureReport.DataSizeOffset], arguments.Length))
        {
            throw new InvalidDataException("Cooling pad effect reply is truncated.");
        }

        return (arguments[Pad.EffectId], arguments[Pad.Flags], arguments[Pad.Rate],
            arguments.Slice(Pad.Colors, colorCount * 3).ToArray());
    }

    private static void ValidateChromaResponse(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte minimumArguments)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(
                request, response, minimumArguments, allowRemainingPacketsMismatch: true))
        {
            throw new InvalidDataException(
                "Cooling pad returned an invalid or out-of-order lighting feature report.");
        }
    }
}
