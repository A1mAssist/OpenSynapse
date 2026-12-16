namespace OpenSynapse.Windows.Lighting;

public enum RazerIotDeviceFamily
{
    KeyLights,
    GameRoom,
}

/// <summary>
/// A LAN IoT product admitted by the Razer middleware's rzDeviceIoT implementation.
/// Product names, family assignments and raw product ids are taken from the official
/// per-PID bundles; capability sets (regions/effects) are always read from hardware.
/// </summary>
public sealed record RazerIotProduct(
    ushort ProductId,
    int RawProductId,
    string Name,
    RazerIotDeviceFamily Family,
    string IotType,
    byte DefaultBrightnessPercent)
{
    public static readonly RazerIotProduct KeyLightChroma = new(
        0x030C, 780, "Razer Key Light Chroma", RazerIotDeviceFamily.KeyLights, "keyLights", 70);

    public static readonly RazerIotProduct AetherLampPro = new(
        0x030D, 781, "Razer Aether Lamp Pro", RazerIotDeviceFamily.GameRoom, "gameRoom", 70);

    public static readonly RazerIotProduct AetherLamp = new(
        0x030E, 782, "Razer Aether Lamp", RazerIotDeviceFamily.GameRoom, "gameRoom", 70);

    public static readonly RazerIotProduct AetherLightBulb = new(
        0x030F, 783, "Razer Aether Light Bulb", RazerIotDeviceFamily.GameRoom, "gameRoom", 70);

    public static readonly RazerIotProduct AetherLightStrip = new(
        0x0310, 784, "Razer Aether Light Strip", RazerIotDeviceFamily.GameRoom, "gameRoom", 70);

    public static readonly RazerIotProduct AetherMonitorLightBar = new(
        0x0316, 790, "Razer Aether Monitor Light Bar", RazerIotDeviceFamily.GameRoom, "gameRoom", 70);

    public static readonly RazerIotProduct AetherStandingLightBars = new(
        0x0317, 791, "Razer Aether Standing Light Bars", RazerIotDeviceFamily.GameRoom, "gameRoom", 70);

    /// <summary>
    /// The middleware sends SetChromaFrame (UDP) only for JadeT1, productId 780.
    /// All other catalog products use SetChromaFrameV2 with effect type 0x84.
    /// </summary>
    public bool UsesLegacyFrameCommand => ProductId == KeyLightChroma.ProductId;
}

public static class RazerIotCatalog
{
    public const int RazerVendorId = 0x1532;
    public const byte FrameV2Type = 132;

    private static readonly IReadOnlyDictionary<ushort, RazerIotProduct> Products =
        new[]
        {
            RazerIotProduct.KeyLightChroma,
            RazerIotProduct.AetherLampPro,
            RazerIotProduct.AetherLamp,
            RazerIotProduct.AetherLightBulb,
            RazerIotProduct.AetherLightStrip,
            RazerIotProduct.AetherMonitorLightBar,
            RazerIotProduct.AetherStandingLightBars,
        }.ToDictionary(product => product.ProductId);

    public static IReadOnlyCollection<RazerIotProduct> All => (IReadOnlyCollection<RazerIotProduct>)Products.Values;

    public static bool TryGet(ushort productId, out RazerIotProduct product) =>
        Products.TryGetValue(productId, out product!);

    public static bool IsSupported(ushort productId, ushort vendorId) =>
        vendorId == RazerVendorId && Products.ContainsKey(productId);
}
