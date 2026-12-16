using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

/// <summary>Mouse features selected by the product's own middleware, shared by its connection identities.</summary>
public static class RazerMouseFeatureCatalog
{
    // Products using a shared Chroma lighting surface instead of native HID zones.
    public static bool HasSharedLighting(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x00DD or 0x00E2 or 0x00E7 or 0x00EB;

    // These products declare a smartDimming setting and select the protocol-25
    // implementation. Discovery still requires a valid 07:93 answer before exposing it.
    public static bool SupportsSmartDimming(ushort productId) =>
        RazerProductAliases.Canonical(productId) is
            0x00AF or 0x00C7 or 0x00CC or 0x00D0 or 0x00D3 or 0x00D6 or
            0x00DA or 0x00DD or 0x00E2 or 0x00E7 or 0x00EB or 0xB00A;

    // ScrollModeV2Feature is explicitly enabled in these two product main bundles.
    // The presence of module 62716 in another product's shared chunk is insufficient.
    public static bool SupportsThreeWayScroll(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x00E2 or 0x00E7;

    // The V4 HyperSpeed main config has no scrollWheel feature. Its inherited
    // V3 Pro builders must not advertise a motorized wheel the product does not own.
    internal static bool DeclaresNoScrollControls(ushort productId) =>
        RazerProductAliases.Canonical(productId) == 0x00EB;

    public static bool UsesProfiledScroll(ushort productId) =>
        RazerProductAliases.Canonical(productId) is
            0x0099 or 0x00AA or 0x00CB or 0x00CC or 0x00D6 or 0x00E2 or 0x00E7 or 0xB00A;

    public static bool SupportsScrollLevels(ushort productId) =>
        UsesProfiledScroll(productId) && RazerProductAliases.Canonical(productId) is not (0x0099 or 0x00AA);

    internal static bool UsesLiveOnlySmartDimming(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x00D3 or 0x00DD or 0x00E2 or 0x00EB;
}
