namespace OpenSynapse.Core.Devices;

public readonly record struct RazerAnalogActuation(ushort Press, ushort Release);

/// <summary>Actuation scales from each product's Synapse mapping engine and analog specs.</summary>
public static class RazerAnalogActuationCatalog
{
    public static bool IsFirstGeneration(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x0244 or 0x0266 or 0x0282;

    public static bool IsSupported(ushort productId) => IsFirstGeneration(productId) || RazerProductAliases.Canonical(productId) is
        0x02A6 or 0x02A7 or 0x02B0 or 0x02CF or 0x02D0 or 0x02D1 or 0x02D8 or
        0x02E4 or 0x02E5 or 0x02E6 or 0x02EA or 0x02EB or 0x02F4;

    public static double MinimumMillimeters(ushort productId) => IsFirstGeneration(productId) ? 1.5 : 0.1;
    public static double MaximumMillimeters(ushort productId) =>
        IsFirstGeneration(productId) ? 3.6 : RazerProductAliases.Canonical(productId) == 0x02E6 ? 2.8 : 4.0;

    // Full-travel firmware can return 0xffff rather than the rounded 4.0 mm value (65520).
    public static ushort MaximumThreshold(ushort productId) => IsFirstGeneration(productId) ? byte.MaxValue :
        RazerProductAliases.Canonical(productId) == 0x02E6 ? (ushort)45864 : ushort.MaxValue;

    public static ushort FromMillimeters(ushort productId, double value)
    {
        productId = RazerProductAliases.Canonical(productId);
        if (!IsSupported(productId) || !double.IsFinite(value) ||
            value < MinimumMillimeters(productId) || value > MaximumMillimeters(productId))
            throw new ArgumentOutOfRangeException(nameof(value));

        // The analog-v1 hardware mapping table uses the older 1.5..3.6 mm scale;
        // its host report instead uses seven units per tenth of a millimeter.
        var raw = productId is 0x0266 or 0x0282 ? (value - 1.5) / 2.1 * 255 :
            productId == 0x0244 ? value * 70 : value * 16380;
        return checked((ushort)Math.Round(raw, MidpointRounding.AwayFromZero));
    }

    public static double ToMillimeters(ushort productId, ushort value)
    {
        productId = RazerProductAliases.Canonical(productId);
        if (!IsSupported(productId)) throw new ArgumentOutOfRangeException(nameof(productId));
        var millimeters = productId is 0x0266 or 0x0282 ? value / 255d * 2.1 + 1.5 :
            productId == 0x0244 ? value / 70d : value / 16380d;
        return Math.Round(millimeters, 1, MidpointRounding.AwayFromZero);
    }

    public static RazerAnalogActuation Create(ushort productId, double millimeters)
    {
        productId = RazerProductAliases.Canonical(productId);
        var press = FromMillimeters(productId, millimeters);
        var release = productId == 0x0244 ? Math.Max(1, press - 7) :
            IsFirstGeneration(productId) ? Math.Max(0, press - 12) : Math.Max(256, press - 1638);
        return new(press, checked((ushort)Math.Min(press, release)));
    }

    public static void Validate(ushort productId, RazerAnalogActuation value)
    {
        productId = RazerProductAliases.Canonical(productId);
        if (!IsSupported(productId) || value.Release > value.Press ||
            productId == 0x0244 && value.Press < 16 ||
            value.Press > MaximumThreshold(productId))
            throw new ArgumentOutOfRangeException(nameof(value), "The actuation band is not valid for this device.");
    }
}
