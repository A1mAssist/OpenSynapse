using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

/// <summary>Mouse features selected by the product's own middleware, shared by its connection identities.</summary>
public static class RazerMouseFeatureCatalog
{
    // Products using a shared Chroma lighting surface instead of native HID zones.
    public static bool HasSharedLighting(ushort productId) =>
        RazerDeviceTraits.SharedLighting.Contains(RazerProductAliases.Canonical(productId));

    // These products declare a smartDimming setting and select the protocol-25
    // implementation. Discovery still requires a valid 07:93 answer before exposing it.
    public static bool SupportsSmartDimming(ushort productId) =>
        RazerDeviceTraits.SmartDimming.Contains(RazerProductAliases.Canonical(productId));

    // ScrollModeV2Feature is explicitly enabled in these two product main bundles.
    // The presence of module 62716 in another product's shared chunk is insufficient.
    public static bool SupportsThreeWayScroll(ushort productId) =>
        RazerDeviceTraits.ThreeWayScroll.Contains(RazerProductAliases.Canonical(productId));

    // The V4 HyperSpeed main config has no scrollWheel feature. Its inherited
    // V3 Pro builders must not advertise a motorized wheel the product does not own.
    internal static bool DeclaresNoScrollControls(ushort productId) =>
        RazerDeviceTraits.NoScrollControls.Contains(RazerProductAliases.Canonical(productId));

    public static bool UsesProfiledScroll(ushort productId) =>
        RazerDeviceTraits.ProfiledScroll.Contains(RazerProductAliases.Canonical(productId));

    public static bool SupportsScrollLevels(ushort productId) =>
        UsesProfiledScroll(productId) && !RazerDeviceTraits.NoScrollLevels.Contains(RazerProductAliases.Canonical(productId));

    internal static bool UsesLiveOnlySmartDimming(ushort productId) =>
        RazerDeviceTraits.LiveDimming.Contains(RazerProductAliases.Canonical(productId));
}
